# Wolverine's durable outbox when RabbitMQ is down: 200 of 200 delivered, and what Inline and Buffered sending lose

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with a PostgreSQL and RabbitMQ Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html
- Summary: In a 20 s RabbitMQ outage the durable outbox delivered all 200 messages. Buffered lost 100. Inline lost 2, and also a message sent alone. No exception.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a PostgreSQL and RabbitMQ Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Wolverine.Tests/WolverineOutboxBrokerOutageTests.cs)

An order is saved, and a message about it has to reach RabbitMQ. Then RabbitMQ goes away for 20 seconds. Does the order still commit? Where does the message wait? Does every message arrive, once?

I measured it for the three sending modes of [Wolverine](https://wolverinefx.net/) (WolverineFx, MIT, from JasperFx), with WolverineFx 7.1.1, PostgreSQL 17 and RabbitMQ 4.1. For 200 orders placed during the outage:

- **Durable outbox:** all 200 orders committed, and all 200 messages were delivered after the broker came back (after 4.1 to 8.6 s, over six runs). No duplicates.
- **Durable outbox, broker frozen and then killed** (a separate test, 50 orders)**:** with the default settings, all 50 messages sent during the freeze were lost. With publisher confirms on, none were. So [turn confirms on](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html#publisher-confirms), but know that a save can then hang: here, one took almost 4 minutes.
- **Buffered sending, no outbox:** 100 of the 200 messages were lost, with no exception and no log line about them.
- **Inline sending, no outbox:** no exception either. 2 of 200 messages were lost in each of six runs. A single order sent on its own was lost.
- **Process killed after the commit and before the send, with the outbox:** another node sent all 200, but with the default settings that took 75 to 80 seconds.

This applies to you if a Wolverine service publishes to RabbitMQ and a lost message would be a problem. The advice is in [What to do](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html#what-to-do), and the limits are in [What this test does not cover](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html#not-covered).

**The set-up to copy:** message storage, a durable outbox, and publisher confirms. The confirms are off by default.

```
builder.UseWolverine(opts =>
{
    opts.UseRabbitMq(new Uri(amqp))
        .AutoProvision()    // creates the queue at startup if it is missing
        .ConfigureChannelCreation(o =>
        {
            o.PublisherConfirmationsEnabled = true;           // default: false
            o.PublisherConfirmationTrackingEnabled = true;    // default: false
        });
    opts.PublishMessage<OrderPlaced>().ToRabbitQueue("orders-placed");

    opts.PersistMessagesWithPostgresql(postgres, "wolverine");
    opts.Policies.UseDurableOutboxOnAllSendingEndpoints();
    opts.Services.AddDbContextWithWolverineIntegration<OrdersDb>(
        x => x.UseNpgsql(postgres), "wolverine");
});
```

The packages are `WolverineFx.RabbitMQ`, `WolverineFx.Postgresql`, `WolverineFx.EntityFrameworkCore` and `Npgsql.EntityFrameworkCore.PostgreSQL`. Wolverine 7 also needs `WolverineFx.RuntimeCompilation`, or the app stops at startup, unless you generate its code in advance. A reference to that package is enough when the environment is `Development`. In any other environment, a service with a message handler [does not start without generated code](https://wolverinefx.net/guide/migration.html#deploying-7-0-to-production), by default. Run `dotnet run -- codegen write` before `dotnet publish`; it needs `return await app.RunJasperFxCommands(args);` as the last line of `Program.cs`. If you leave out `AutoProvision()`, make sure that the queue exists: RabbitMQ also confirms a message that no queue receives, and then the message is gone.

Then publish through `IDbContextOutbox<T>`, as in [the test setup](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html#setup), or from a handler with [the transactional middleware](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html#what-to-do).

A transactional outbox stores each outgoing message in your database, in the same transaction as your data. A background agent sends it afterwards. Wolverine has one built in. For one without a library, see [the outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html). I also tested [MassTransit's publish during a broker outage](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html).

## What the Wolverine docs say about each mode

- Inline sending: "calling `IMessageBus.SendAsync()` immediately sends the message to the external message broker", and "In the absence of a durable inbox/outbox, using inline endpoints is 'safer' in terms of guaranteed delivery." ([Wolverine runtime guide](https://wolverinefx.net/guide/runtime.html))
- Buffered sending: "messages in the in memory queues can be lost in the case of the application shutting down unexpectedly". Buffered is for cases "where messages are ephemeral or expire and throughput is more important than delivery guarantees." (same page)
- Durable sending: "You will need to use `Durable` endpoints in order to truly take advantage of the persistent outbox mechanism in Wolverine." (same page)
- A dead node: "If any node of a Wolverine system that uses durable messaging goes down before all the messages are processed, the persisted messages will be loaded from storage and processed when the system is restarted." ([durable messaging](https://wolverinefx.net/guide/durability/)) And: "with the defaults a node that stops writing health checks is ejected after a little over a minute." ([leadership and troubleshooting](https://wolverinefx.net/guide/durability/leadership-and-troubleshooting.html))

## The test setup

One host, one message type, one RabbitMQ queue. Each "request" inserts one order row and publishes `OrderPlaced`.

### With the outbox

Both the order and the message go through `IDbContextOutbox<T>`, so they are in one transaction. The test project also references the package `WolverineFx.RuntimeCompilation` and calls `opts.UseRuntimeCompilation()`; the call is optional.

```
builder.UseWolverine(opts =>
{
    // as tested; in production also turn on publisher confirms, see "What to do"
    opts.UseRabbitMq(new Uri(amqp)).AutoProvision();
    opts.PublishMessage<OrderPlaced>().ToRabbitQueue("orders-placed");

    opts.PersistMessagesWithPostgresql(postgres, "wolverine");
    opts.Policies.UseDurableOutboxOnAllSendingEndpoints();
    opts.Services.AddDbContextWithWolverineIntegration<OrdersDb>(
        x => x.UseNpgsql(postgres), "wolverine");
});

// one request
var outbox = scope.ServiceProvider.GetRequiredService<IDbContextOutbox<OrdersDb>>();
outbox.DbContext.Orders.Add(new Order { Id = id, PlacedAt = DateTimeOffset.UtcNow });
await outbox.PublishAsync(new OrderPlaced(id));
await outbox.SaveChangesAndFlushMessagesAsync();
```

### Without the outbox

There is no message storage. The request saves the order with a plain `DbContext`, then calls `IMessageBus.PublishAsync`: save, then publish. I tried two sending modes:

- **Inline.** This is Wolverine's default for a RabbitMQ queue (`RabbitMqQueue.cs` sets `Mode = EndpointMode.Inline`). I still wrote `.SendInline()` to make it explicit.
- **Buffered**, with `.BufferedInMemory()`.

### The two scenarios

1. **Broker outage.** With the host running, `rabbitmqctl stop_app` stops RabbitMQ (the container and its port stay). 200 orders are placed, one after the other. After 20 seconds, `start_app` starts it again. I ran it with the outbox, with Inline, and with Buffered. Inline also ran with a single order; section 6 explains why.
2. **Crash after commit.** A child process with the outbox places 200 orders while RabbitMQ is stopped. Three seconds later the test kills it (`Process.Kill`, a SIGKILL on Linux). Then RabbitMQ starts again, and a new host starts in the test process. It is a new Wolverine node, like a restarted pod or a second instance.

### How losses and duplicates are counted

The consumer is a plain RabbitMQ.Client loop. It runs once nothing has changed for a while, and counts the messages by `OrderId`. A duplicate is an order seen twice. A loss is an order row with no message.

The test also counts the rows in `wolverine.wolverine_outgoing_envelopes`, grouped by `owner_id`, and polls the queue depth every 250 ms to time the delivery. An envelope is Wolverine's wrapper around one message.

Why 200 orders? Wolverine keeps at most 100 envelopes in memory per sending agent while sending is failing (`Endpoint.MaximumEnvelopeRetryStorage = 100`). 200 shows what happens past that limit.

The [test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Wolverine.Tests/WolverineOutboxBrokerOutageTests.cs) asserts the counts. Every number below is from six runs, each on its own GitHub machine. Where the runs differ, the range is given.

## The results

| Mode | Caller saw | Orders committed | Where the messages waited | Delivered after the broker came back | Lost | Duplicates |
|---|---|---|---|---|---|---|
| Durable outbox, 200 orders | no exception, 200 calls in 0.3 to 0.6 s | 200 | 200 rows in the outbox table: 100 owned by the node, 100 unowned | all 200, by 4.1 to 8.6 s | 0 | 0 |
| Inline, 200 orders | no exception, 200 calls in 0.5 to 1.0 s | 200 | in memory, in a retry queue | 198, one at a time, from 3.6 to 4.1 s until 43.4 to 44.2 s | 2 (orders #1 and #2) | 0 |
| Inline, 1 order | no exception | 1 | in memory, in a retry queue | 0 | 1 | 0 |
| Buffered, 200 orders | no exception, 200 calls in 0.1 to 0.2 s | 200 | in memory, at most 100 | 100, at 3.6 to 4.3 s | 100 (orders #1 to #100) | 0 |
| Durable outbox, process killed | (child process) 200 commits | 200 | 200 rows: 100 owned by the dead node, 100 unowned | all 200, by 74.8 to 79.9 s after the kill | 0 | 0 |

One outbox run, as the test prints it (shortened):

```
DurableOutbox: 200 orders placed while RabbitMQ was stopped (21.2 s outage)
  caller: 200 calls returned normally, 0 threw; 200 calls took 0.3 s
  orders committed: 200
  outbox rows right after the calls: 200; 3 s later by owner: owner 0: 100, owner 1: 100
  after restart: first message in queue at 4.0 s, all 200 at 5.3 s
  consumer: 200 messages, 200 distinct orders, 0 duplicates, 0 orders with no message
  outbox rows at end: 0
  trace: 0.0s queue 0 outbox 200; 4.0s queue 100 outbox 100; 5.3s queue 200 outbox 0
  wolverine log: Error Sending agent for rabbitmq://queue/orders-placed is latched@0.5s
    | Information Sending agent for rabbitmq://queue/orders-placed has resumed@25.5s
    | Information Recovered 100 messages from outbox for destination rabbitmq://queue/orders-placed@26.9s
```

## 1. With the outbox, the commit does not need RabbitMQ

All 200 requests returned normally while the broker was down. They took 0.3 to 0.6 seconds in total, with commits that do not wait for the disk (the Testcontainers default for PostgreSQL). All 200 orders were committed, and right after the last call there were exactly 200 rows in `wolverine_outgoing_envelopes`. The message is a row in the same transaction as the order, so the broker is not part of the commit at all.

The sending agent noticed the outage on its own. Within a second it logged `Sending agent for rabbitmq://queue/orders-placed is latched`. "Latched" means the circuit breaker is open: after `FailuresBeforeCircuitBreaks` (3) failed sends, the agent stops sending, and a watcher pings the broker every `PingIntervalForCircuitResume` (1 second) until it answers (`Endpoint.cs`, `SendingAgent.cs`, `CircuitWatcher.cs`).

## 2. Where they wait: 100 in memory, 100 handed back to the database

Three seconds after the calls, the 200 rows were split: 100 owned by the running node, and 100 with `owner_id = 0`, which means any node may pick them up.

That is the 100-envelope limit at work. `DurableSendingAgent` keeps up to `MaximumEnvelopeRetryStorage` envelopes in memory for the retry, and reassigns the rest to "any node" in the table (`DurableSendingAgent.enqueueForRetryAsync`). Nothing was dropped here. The rows stay until the publish call returns without an error. Without publisher confirms, that does not prove that the broker has the message ([What to do](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html#what-to-do)).

This is the main difference from buffered sending, which has the same limit but no table behind it (section 5).

## 3. After the outage: all 200 within seconds, no duplicates

The circuit resumed 3.5 to 4.1 seconds after `start_app`. That includes RabbitMQ's own start. The 100 messages held in memory went out first.

The 100 unowned rows were picked up by Wolverine's durability agent. It polls the table every `ScheduledJobPollingTime` (5 seconds, `DurabilityAgent.cs`) and skips a destination while its sender is latched (`DestinationRecovery.RecoverOutgoingAsync`). It logged `Recovered 100 messages from outbox`.

All 200 were in the queue 4.1 to 8.6 seconds after the broker came back. The outbox table was empty at the end. The consumer got 200 messages for 200 different orders: no loss and no duplicates, in all six runs.

## 4. A killed process: the new node sent everything, after about a minute

The child process committed 200 orders and was killed while RabbitMQ was still down. At that moment the table held 200 rows: 100 owned by the child's node (node 1) and 100 unowned. The broker came back 1.1 to 1.9 seconds after the kill, and the new host (node 2) was running at 1.2 to 2.2 seconds.

Then nothing happened for about a minute. The test's output for one run (shortened):

```
Crash: child process placed 200 orders with RabbitMQ stopped, then was killed
  outbox at kill: 200 rows, by owner: owner 0: 100, owner 1: 100
  nodes at kill: node 1 (health check 1 s ago)
  after kill: broker back at 1.1 s, new host started at 1.2 s
  first message in queue at 68.8 s, all 200 at 78.9 s after the kill
  consumer: 200 messages, 200 distinct orders, 0 duplicates, 0 orders with no message
  outbox rows at end: 0; nodes at end: node 2
  wolverine log: Node 2 successfully assumed leadership@14.2s
    | Recovered 100 messages from outbox@68.8s
    | Warning Ejected stale node (assigned node number 1) after 2 consecutive missed health checks@74.2s
    | Recovered 100 messages from outbox@78.8s
```

Over the six runs these steps came at 66.7 to 69.8 s (first 100), 74.2 to 75.2 s (ejection) and 74.8 to 79.9 s (all 200). In every run each message arrived exactly once.

### The 100 unowned rows waited for `StaleNodeTimeout`

The first batch went out before the dead node was ejected. Recovery only claims rows with `owner_id = 0` (the select in `PostgresqlMessageStore.cs`), so those were the 100 unowned rows.

They went out about 68 to 72 seconds after the dead node's last health check. That is within two 10-second health checks after the 1-minute `StaleNodeTimeout` had passed (1 minute is the default, `DurabilitySettings.cs`). The docs say that once a node's health check is that old, "the other nodes stop routing work to it right away", and the heartbeat code hands what the stale node was running to the live nodes (`NodeAgentController.HeartBeat.cs`).

I read that as the database's durability agent moving from the dead node to node 2. The logs do not show that step directly. Later, node 2 also logged that it could not confirm the database agent had started on the dead node, which fits, but I did not trace the assignment.

### The dead node's own 100 rows waited for its ejection

With `HealthCheckPollingTime` 10 seconds and `StaleNodeEjectionThreshold` 2, node 2 deleted node 1's row after two stale checks. That releases "every inbox and outbox envelope it owned" (the log line says so too). Recovery sent them up to 5 seconds later.

### The settings that control crash recovery

The main one is `opts.Durability.StaleNodeTimeout`, together with `HealthCheckPollingTime` and `StaleNodeEjectionThreshold`. You can lower the timeout, but the docs warn about a node that is only paused (a long GC, a frozen VM). It gets ejected while alive and its work is recovered by others, which can mean duplicates. [From 7.3](https://wolverinefx.net/guide/durability/leadership-and-troubleshooting.html), a node that finds it was ejected no longer sends the outgoing messages it still held, but a send that was already under way can still arrive twice (from the docs; I tested 7.1.1). The docs suggest setting it "comfortably above the longest pause you've seen".

There is also `OutboxStaleTime` (1 hour by default since 7.0), a backstop for rows a live node owns and has lost track of. It did not play a part here. In an outage longer than that, it also releases rows that a live node still holds, and those messages can be sent twice ([from the docs](https://wolverinefx.net/guide/migration.html), not tested). So set it longer than the longest outage you expect.

## 5. Buffered, without the outbox: the oldest 100 are dropped, silently

With `.BufferedInMemory()` and no message storage, all 200 calls returned in 0.1 to 0.2 seconds, without an exception. All 200 orders were committed. When the broker came back, 100 messages arrived, all at once, after 3.6 to 4.3 seconds. The other 100 never did. In every run the missing ones were orders #1 to #100, the oldest.

That is `BufferedSendingAgent.EnqueueForRetryAsync`: when more than `MaximumEnvelopeRetryStorage` envelopes wait, it removes the extra ones from the front of the list. It does not log them. The test collected 429 error log lines in each run, mostly failed channel and send attempts, but no line said that 100 messages were dropped.

The docs position Buffered as giving up delivery guarantees for throughput, and name an unexpected shutdown as one way to lose messages. What they don't spell out is that a broker outage alone, with more than 100 messages waiting, drops the oldest. Here the application kept running, and a 20-second outage was enough.

## 6. Inline: no exception either, and the result depends on traffic

I expected Inline to throw. The docs say it "immediately sends the message". It does try to send right away, inside the caller's `PublishAsync`. But when that first attempt fails, the caller is not told.

This is by design: a comment in `InlineSendingAgent.cs` describes exactly this, retry in the background and drop after the last attempt. In 7.1.1 the inline sender hands the message to a JasperFx `RetryBlock`, which logs the error and retries it on a background worker. It retries 3 more times, with pauses of 50, 100 and 250 ms. That is 4 send attempts in all, which Wolverine logs as "after 3 attempts". Then it logs `Discarding message ... after 3 attempts` at Information level (`InlineSendingAgent.cs`; `RetryBlock.cs` in JasperFx 3.24.2). The doc comment on `DurabilitySettings.UseSyncRetryBlock` describes the same default: "it will give control to caller and retry on other thread in async manner".

### With 200 orders: 198 arrived, because they were queued

All 200 calls returned normally in 0.5 to 1.0 seconds, and 198 of the 200 messages arrived. That looks fine, but it is a side effect of the queue. The block has one worker and works through the messages one by one, with a pause before each attempt. With 200 messages queued, most of them had not used up their 4 attempts when the broker came back after 20 seconds.

Only the first two had. They were logged as discarded (in three runs, the second one only after the restart of the broker had begun), and they were the two lost orders, #1 and #2, in every run. The other 198 trickled in from about 4 seconds until about 44 seconds.

### With 1 order: lost

With a single order, there was no queue to wait in. The message used its 4 attempts within the outage, was discarded, and never arrived. The caller saw no exception and the order was committed. In a quiet system, that single-message case is the normal one.

### `UseSyncRetryBlock = true`: the caller gets the exception

`opts.Durability.UseSyncRetryBlock = true` makes the inline sender wait for the send. I tested it separately, without a database. With RabbitMQ stopped, `PublishAsync` threw an `InvalidOperationException` ("Channel has not been started for this sender") after 0.4 seconds, in every run. With the default it returned normally and the message was lost. But with save-then-publish the order is already committed when the exception comes, so the caller still has to do something with the failure. That is the problem the outbox solves; see [what to do when an outbox publish fails](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html).

On a frozen broker (`docker pause`), that setting alone gave no exception: the call returned at once. With publisher confirms on as well, it threw the same exception, but only after almost 3 minutes (almost 4 in 1 of 15 runs). The message still arrived when the broker was back. So this exception does not prove that the message was not sent.

The same test showed one more loss. A message that Inline had sent before the outage, and that was still waiting in a classic queue, was gone after the broker restart. Wolverine marks messages as persistent only on durable endpoints (`RabbitMqSender.cs` in 7.1.1).

## What to do

- **Use the durable outbox for messages that must not be lost.** `PersistMessagesWithPostgresql` plus `UseDurableOutboxOnAllSendingEndpoints()` (or `.UseDurableOutbox()` per endpoint), and send through Wolverine's transactional middleware or `IDbContextOutbox<T>`. In this test it kept the commit independent of RabbitMQ, delivered 200 of 200 after the outage, and lost nothing when the process was killed. It needs publisher confirms as well, see below.
- **In message handlers, check that the transactional middleware is on.** For EF Core that is `opts.UseEntityFrameworkCoreTransactions()` plus `opts.Policies.AutoApplyTransactions()` ([docs](https://wolverinefx.net/guide/durability/efcore/transactional-middleware.html)). Without it, Wolverine stores a handler's outgoing messages only after the handler has returned. If the database refuses those writes for about 400 ms, [the docs say](https://wolverinefx.net/guide/durability/) the outgoing message is lost, while the incoming one is still marked as handled. For handlers that do not use a database session, `opts.Durability.PersistOutgoingMessagesBeforeCompletion = true` (since 7.0) makes that a failure of the incoming message instead. I read this in the docs; I did not test it.
- **Do not count on Inline or Buffered to tell you about a lost message.** Neither threw with the default settings. With `UseSyncRetryBlock = true`, Inline does when the broker is stopped, but not when it is frozen ([section 6](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html#inline)). A broker restart can also lose Inline messages that are already in a classic queue. Buffered dropped the oldest messages beyond 100 without a log line. Inline logged each discard at Information level, among more than a thousand error lines in the 200-order run. If you use them, keep them for messages you can afford to lose, as the docs suggest.
- **Know your crash recovery time.** With the defaults, the first messages committed by a node that died were sent by another node after 67 to 70 s, and all of them after 75 to 80 s. If that is too long, tune `StaleNodeTimeout`, keeping it above your longest pause.
- **Make consumers idempotent anyway.** An outbox sends at least once. I saw no duplicates after the 20-second outage. But in one trial with a frozen broker and confirms on, 6 orders arrived as 11 messages (in 5 later runs, as 6). A node that is ejected while alive, or a send that succeeds just before the delete fails, can send a message twice. See [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).
- **Do not count on the order after an outage.** With more than 100 messages waiting, the first ones go out from memory and the rest later from the table. New messages can overtake those (I did not measure the order).

### Turn on publisher confirms

With confirms, the broker acknowledges each publish. Without them, the outbox can still lose messages. The code is in [the set-up to copy](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html#setup-to-copy). They are off by default, except under `DurabilityMode.ServerlessWithOutbox`. Without them, the outbox deletes the row once the publish call returns, not once the broker has the message.

I tested that separately: I froze the broker, placed 50 orders, then killed and restarted the broker. Without confirms, all 50 messages were lost and the outbox table was empty. With confirms, all 50 arrived. Both in 5 of 5 runs of [this test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Wolverine.Tests/WolverineOutboxPublisherConfirmsTests.cs).

**The price: a save can hang.** With confirms on, `SaveChangesAndFlushMessagesAsync` also waits for the broker's answer. On the frozen broker, the first order was saved, but the call took almost 4 minutes to return, until the client dropped the dead connection. The next 49 orders, placed after that, took under a second each. Orders placed during those minutes hang too. In a separate test, 5 orders placed at once all took almost 4 minutes, and one placed 30 seconds later returned at about the same moment as those 5 (5 of 5 runs). Without confirms, no call waited.

So do not let a user wait for this call without a time limit. The cancellation token does not help: in 7.1.1 it covers the save, not the send. `.WaitAsync(timeout)` on the call ends your wait, not the send. I tested it with a limit of 5 seconds and a broker frozen for 30. The caller got a `TimeoutException`, but the order was saved, and its message arrived after the broker came back (5 of 5 runs, and 5 of 5 with the broker killed and restarted). So after a timeout, place the order again only with the same order id. A check first is not enough, because the save may still be running. With the same id, the primary key stops a second order, and a duplicate key error means that the first one was saved. [RabbitMQ publisher confirms in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html) shows what an unconfirmed publish hides.

### Watch the outbox table

In the 20-second outage this table held the whole backlog, and it is the place to see that messages are waiting.

```
select owner_id, count(*) from wolverine.wolverine_outgoing_envelopes group by owner_id;
select node_number, health_check from wolverine.wolverine_nodes;
```

- **`owner_id` is 0:** any node may send the row. Once the broker is back, Wolverine looks for these every 5 seconds. After a crash it can take longer: in [my crash test](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html#crash) these rows waited about a minute, although another node was running.
- **`owner_id` is a node with a recent health check:** that node holds the message and sends it when its connection is back.
- **`owner_id` is a node with an old health check:** that node is probably dead. With the defaults, its rows are released after a little over a minute ([section 4](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html#crash)).

## What this test does not cover

- **Buffered with fewer than 100 waiting messages.** From the source it should keep them all and send them when the circuit resumes, so a single order would likely arrive, where Inline lost it. I did not run it.
- **Other machines.** Timings are from GitHub's machines with 4 virtual processors, with Testcontainers. The counts should carry over; the seconds will not exactly.
- **Other versions and topologies.** WolverineFx 7.1.1, PostgreSQL 17, RabbitMQ 4.1, a single-node broker, one queue, one message type.
- **Run-to-run variation.** The counts were the same in all six runs. Runs on my own machine gave the same outbox and Buffered counts, but Inline sometimes lost another number: 1 order in one run, 5 and 11 in two runs while the machine was busy.
- **Other kinds of outage.** The broker was stopped with `rabbitmqctl stop_app`, which closes connections cleanly. A frozen broker (`docker pause`) behaves differently: see publisher confirms in [What to do](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html#what-to-do). A dropped network is not tested.
- **Outages of other lengths.** Inline's losses depend on outage length and traffic; I measured one 20-second outage with 1 and with 200 messages.
- **Handlers and middleware.** Wolverine message handlers and HTTP endpoints with transactional middleware. I used `IDbContextOutbox<T>` from plain code. Marten was not tested.
- **Settings left at their defaults.** Lower `StaleNodeTimeout` values. The results table was measured without publisher confirms.
- **Other shutdowns.** A graceful shutdown during the outage, and a crash with more than one live node.
- **The order of delivery.** The test counts messages per order id; it does not look at the order they arrive in. Two paths sent them after the outage, 100 from memory and 100 recovered from the table, so I cannot say that messages arrive in the order they were published.
- **The receiving side.** The durable inbox and what a consumer does with duplicates.

More: [the outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), [MassTransit Publish when RabbitMQ goes away](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html), and [when an outbox publish fails](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html).

**Coming from MassTransit v8?** [Check these points before you switch](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html#waiting).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
