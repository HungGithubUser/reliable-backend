# RabbitMQ in .NET, tested: where messages get lost, duplicated or stuck

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html
- Summary: RabbitMQ messages lost, processed twice, or a consumer that stopped after a restart? Find the symptom, read the answer, and check your .NET code in 10 minutes.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 (rewritten 25 December 2026) · A guide to the RabbitMQ articles on this site · [the tests](https://github.com/HungGithubUser/reliable-orders)

**RabbitMQ can deliver a message twice, and with default settings it can lose one without an error.** Find what you see, read the one-line answer, and open the article for the test and the fix.

- [**Messages are missing**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#lost): a publish without confirms, a consumer with autoAck, or a queue without a dead-letter exchange.
- [**Messages are processed twice**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#twice): the handler did its work, but the broker never got the ack.
- [**The consumer stopped after a restart or a lost connection**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#stopped): an old client version, or a handler that never ends.
- [**The queue is stuck, slow, or one message loops**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#stuck): a handler threw without a nack, or a nack used `requeue: true`.
- [**You are setting up a new queue**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#settings): the safe settings, with the reason for each and code to copy.
- [**You want to know if your service is safe**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#ten-minutes): a check of ten minutes.

The numbers come from my own tests with RabbitMQ.Client 7 or MassTransit against a real broker in Docker, not from a client's system. Most tests are public, in [reliable-orders](https://github.com/HungGithubUser/reliable-orders).

## First, look up two version numbers

The same C# code behaves differently on another version. Run `rabbitmqctl version` on the broker, and `dotnet list package --include-transitive` in your project.

| You run | What to know |
|---|---|
| RabbitMQ.Client 7 before 7.3.0 | One reconnect that gets no answer [can stop the consumer for good](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#stopped) |
| RabbitMQ.Client 7.3.0 or later | The client reconnects only [after your running handlers have ended](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#hanging-handler) |
| RabbitMQ 4.0 or later, quorum queue | A message that keeps failing is [dropped after 21 deliveries](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html), unless there is a dead-letter exchange. Every lost connection counts, also for good messages that wait in the prefetch |
| RabbitMQ up to 4.2 | An ack that comes too late [closes the whole channel](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html) |
| RabbitMQ 4.3 or later | An ack that comes too late can [pass without an error](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html), and only quorum queues have this timeout. A nack with `requeue: true` [can loop without end](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html) |

## Messages are missing

- [The publish succeeded, but the message is not in the queue](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html): turn on publisher confirms. Without them, 20 publishes to a full queue all succeeded and 10 messages were gone. Confirms report this only if the queue uses `reject-publish`, as in the test. By default a full queue [drops its oldest messages](https://www.rabbitmq.com/docs/maxlength#overflow-behaviour), and no publish fails. If no queue is bound for a message, you also need `mandatory: true`.
- [A consumer crash lost messages](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html): use manual acks. With autoAck the broker had sent all 10 messages, and none came back. With manual acks and prefetch 5, the 5 messages in progress came back.
- [A message disappeared after about 20 tries](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html): add a dead-letter exchange. A quorum queue on RabbitMQ 4.0 or later delivers a message 21 times by default, then drops it. Make the dead-letter queue a quorum queue too: a classic one lost the message when a broker restart was the last failure.
- [The order was saved, but its event was never published](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html): use an outbox, because saving and publishing are two separate writes. It also helps in an outage: RabbitMQ.Client [does not keep messages that you publish while the connection is down](https://www.rabbitmq.com/client-libraries/dotnet-api-guide) (from the docs).
- [The MassTransit outbox does not send the event](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html): publish first, then save. With the bus outbox, a `Publish` after `SaveChangesAsync` outside a consumer is silently dropped, on MassTransit 8.3.2 and 8.5.13.

## Messages are processed twice

**Make the handler safe to repeat.** [Insert the message id in the same database transaction as the change](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), under a unique key. You need this for every cause below. The examples there use Kafka, but the rule is the same: ack after the transaction. The causes:

- [The connection was lost while the handler worked](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html): the broker gives the message out again. **Do not count on an error at the ack.** In a local test I cut the connection during a 60-second handler. With RabbitMQ.Client 7.2.2 the message ran again while the first run was still busy, and the late ack raised no error (10 of 10 runs). With 7.3.1 the ack threw `AlreadyClosedException`, and the message ran again after the reconnect (10 of 10). An ack from work that goes on after the handler has returned raised no error on 7.3.1 either (10 of 10).
- [RabbitMQ restarted while a handler was running](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html): the ack failed and the handler ran again. A 20-second freeze with the default heartbeat caused no duplicate. Measured with MassTransit.
- [A handler ran longer than the consumer timeout](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html) (30 minutes by default): the broker gives the message to another consumer. The time that a message waits in the prefetch counts too. On RabbitMQ 4.4 with prefetch 1, the late ack raised no error. On 4.1 the broker closed the channel.

The `Redelivered` flag does not tell you what to do. It means that the message was delivered before, not that your handler finished.

## The consumer stopped after a restart or a lost connection

A broker restart alone does not cause this: with quick handlers, RabbitMQ.Client 7.2.1, 7.2.2 and 7.3.1 all recovered from one. Restart the service to get going again, then look for the cause:

- **The client is older than 7.3.0**: upgrade. One reconnect that was accepted but never answered could [stop automatic recovery](https://github.com/rabbitmq/rabbitmq-dotnet-client/issues/1871) without a recovery error event. In [this test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/StuckReconnectTests.cs), 7.3.1 recovered and 7.2.2 was still not consuming after 75 seconds (RabbitMQ 4.1, 5 of 5 runs each). In local runs, 7.2.2 was still not consuming after 10 minutes (3 of 3). With RabbitMQ 4.4.2, watched for 75 seconds, the result was the same (5 of 5).

- **A handler never ends**: pass `ea.CancellationToken` to your database and HTTP calls. Since 7.3.0 the client [closes its channels before it reports the lost connection](https://github.com/rabbitmq/rabbitmq-dotnet-client/releases/tag/v7.3.0), and closing a channel waits, without a time limit, for its running handlers. The release notes give the new order, but not this effect. The token is cancelled when the connection is lost, so a handler that passes it on ends at once. I cut the connection for one second, in a local test on RabbitMQ 4.1.8 and 4.4.2 (10 runs per line):

  | The handler, at the cut | Client 7.2.2 is back after | Client 7.3.1 is back after |
  |---|---|---|
  | Uses `ea.CancellationToken` | 6 s | 6 s |
  | Works for 60 s and ignores the token | 6 s | **65 s** |
  | Never ends | 6 s | **not within 120 s** |

  A second test program gave the same result on 7.3.0 too, and also when I restarted the broker: a handler that never ended kept the client disconnected for the whole 120 seconds. With the token, 7.3.0 and 7.3.1 came back as fast as 7.2.2 (3 runs each, on both brokers).

  **How to recognise it on 7.3:** `connection.IsOpen` stays false, but `ConnectionShutdownAsync` was not raised. So upgrade, and pass the token too. One hanging handler keeps every channel of its connection down, so give publishers their own connection.

- **The broker closed only the channel, or cancelled the consumer**, for example [after the consumer timeout](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html): [automatic recovery does not repair that](https://www.rabbitmq.com/client-libraries/dotnet-api-guide). Open a new channel and subscribe again, and fix the error that closed it. Never ack a message from the old channel on the new one: that [can remove another message](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html#what-to-do) that nobody handled.

- **The first connection failed**: automatic recovery [does not start then](https://www.rabbitmq.com/client-libraries/dotnet-api-guide) (from the docs). Retry it in your own code.

**To notice it next time**, test `connection.IsOpen`, `channel.IsOpen` and `consumer.IsRunning` in your health check. If one stays false, dispose the old connection and open a new one, and keep trying while the broker is down. Upgrade first: on 7.2.2, `IsRunning` stayed false on a working consumer after a reconnect during a slow handler (10 of 10 runs). With a handler that never ended, `DisposeAsync` took 20 seconds on 7.3.1, and the new connection then handled the message (5 of 5 runs on RabbitMQ 4.4.2). The old handler can still be running then, so the work can overlap, and everything else on the old connection stops too. Also alert on a queue with 0 consumers.

## The queue is stuck, slow, or one message loops

- [The consumer looks healthy but gets no messages](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html): first give the queue [a dead-letter exchange](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html), then catch the exception and nack with `requeue: false`. Without that exchange, the nack deletes the message. A handler that throws leaves its message unacked until the channel closes, and with prefetch 1 that stops the consumer.
- [A failing message comes back at once, again and again](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html): do not nack with `requeue: true`. Use a dead-letter exchange. On a classic queue nothing stops this loop. On a quorum queue the delivery limit stops it only up to RabbitMQ 4.2 (4.2.9 still did; 4.3.9 and 4.4.2 did not).
- [You want to retry after a delay](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html#built-in-retry): use the retry built into quorum queues from 4.3 (requeue with reject, not nack), and a wait queue on older brokers and classic queues. [Retry only what a later attempt can fix](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html), then park the message where someone looks at it.
- [PRECONDITION_FAILED after adding a dead-letter exchange](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html): you cannot add arguments to an existing queue. Set the exchange with a policy.
- [The queue grows, and a higher prefetch does not help](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html): set `consumerDispatchConcurrency`. By default the .NET client [runs one handler at a time](https://www.rabbitmq.com/client-libraries/dotnet-api-guide) per channel, and the other messages wait in its memory.
- [Publishing became slow with confirms](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html): send in batches and check every publish. On a classic queue, awaiting each confirm gave 2,000 to 4,100 messages a second, and batches of 100 were 14 to 17 times faster. A quorum queue waits until the message is safely on disk, so awaiting each confirm took [1.3 to 3.8 times as long](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/PublisherConfirmTests.cs).
- [MassTransit `Publish` hangs while the broker is down](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html): pass a token with a deadline, and treat a cancelled publish as "maybe delivered". Without a token it never threw.

## Safe settings for RabbitMQ.Client 7

They do not replace [a handler that is safe to repeat](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

| Setting (default) | Set it to | Why |
|---|---|---|
| **Publishing** |  |  |
| Confirms and tracking, in `CreateChannelOptions` (off) | Both on | Without them, a rejected publish looks like a success |
| `CancellationToken` on a publish (no time limit) | A deadline, for example 10 seconds. After a timeout, publish again with the same id: the first try may or may not be stored | During a [memory or disk alarm](https://www.rabbitmq.com/docs/alarms) the broker blocks publishers. In my test on RabbitMQ 4.1, a publish without a token waited the full 3 minutes of a memory alarm |
| `MessageId` (empty) | Your own id, the same on every attempt | The consumer can then [skip the second copy](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) |
| `mandatory` (`false` in the short call) | `true`, or an alternate exchange | A message that no queue is bound for is confirmed and dropped |
| `Persistent` (off) | `true`, on a durable queue | A broker restart [discards other messages](https://www.rabbitmq.com/docs/queues) in a classic queue. Quorum queues [store every message on disk](https://www.rabbitmq.com/docs/quorum-queues) (both from the docs) |
| **Consuming** |  |  |
| `autoAck` (you must choose) | `false`, and ack after the work is committed | With `true`, a crash loses everything the consumer had received |
| Prefetch (0, no limit) | An explicit number. RabbitMQ's guidance is [100 to 300](https://www.rabbitmq.com/docs/confirms) for speed; 1 is the most careful | A crash sends back up to this many messages per consumer |
| `consumerDispatchConcurrency` (1) | 1 if order matters. Otherwise more, with a prefetch at least as high, and handlers that can run side by side | A prefetch of 5 does not run 5 handlers at once |
| `requeue` on a nack (you must choose) | `false`, once the queue has a dead-letter exchange | A message that always fails comes back at full speed |
| `AutomaticRecoveryEnabled` and `TopologyRecoveryEnabled` (on) | Leave both on, and do not subscribe again after a normal reconnect | The client restores the consumer itself. A second subscribe gives you two |
| **The queue** |  |  |
| `x-queue-type` (classic) | `quorum`, if you cannot lose the message | It can survive the loss of a broker node, if you run three nodes (from the docs) |
| Dead-letter exchange (none) | One for every work queue; by policy if the queue exists | Without it, rejected messages and those over the delivery limit are deleted |
| Consumer timeout (30 minutes) | Well above your slowest handler times the prefetch. From RabbitMQ 4.3 only quorum queues have one | The message goes to another consumer while the first still works |

### The same settings as code

For new queues. On an existing queue these arguments fail with `PRECONDITION_FAILED`. `connection`, `body`, `messageId`, `stoppingToken`, `HandleAsync` and `LogError` are yours. To keep it short, publisher and consumer share one connection here. In a service, use two. When the handler fails, the message goes to `orders.dlq` at once. So while your database is down, every message ends up there. A [retry after a delay](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html#delayed-retries) prevents that only for an outage shorter than all its waits together: about 6 seconds with the settings in that post.

```csharp
// Publisher: confirms and tracking on
await using var publisher = await connection.CreateChannelAsync(new CreateChannelOptions(
    publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true));

// Queues: a quorum work queue, and a quorum dead-letter queue behind a fanout exchange
var quorum = new Dictionary<string, object?> { ["x-queue-type"] = "quorum" };
await publisher.ExchangeDeclareAsync("orders.dlx", "fanout", durable: true);
await publisher.QueueDeclareAsync("orders.dlq", durable: true, exclusive: false,
    autoDelete: false, quorum);
await publisher.QueueBindAsync("orders.dlq", "orders.dlx", routingKey: "");
await publisher.QueueDeclareAsync("orders", durable: true, exclusive: false,
    autoDelete: false, new Dictionary<string, object?>(quorum)
    {
        ["x-dead-letter-exchange"] = "orders.dlx"
    });

// Publish: persistent, with your own id, returned if no queue takes it, with a time limit
using var deadline =
    CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
deadline.CancelAfter(TimeSpan.FromSeconds(10));
var props = new BasicProperties { Persistent = true, MessageId = messageId };
await publisher.BasicPublishAsync("", "orders", mandatory: true, props, body,
    deadline.Token);

// Consumer: its own channel, 4 handlers at once, at most 8 unacked messages
await using var channel = await connection.CreateChannelAsync(
    new CreateChannelOptions(false, false, consumerDispatchConcurrency: 4));
await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 8, global: false);

var consumer = new AsyncEventingBasicConsumer(channel);
consumer.ReceivedAsync += async (_, ea) =>
{
    try
    {
        await HandleAsync(ea, ea.CancellationToken);
    }
    catch (OperationCanceledException) when (ea.CancellationToken.IsCancellationRequested)
    {
        return;   // the channel is closing: the broker requeues the message
    }
    catch (Exception ex)
    {
        LogError(ex);
        // to orders.dlq
        await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false);
        return;
    }
    // outside the try, after the commit
    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false);
};

// last, when the handler is attached
await channel.BasicConsumeAsync("orders", autoAck: false, consumer);
```

I ran this code with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1.8 and 4.4.2, 5 times each, with 41 messages. The 37 good ones were handled once, the 4 bad ones were in `orders.dlq`, and nothing was left in `orders`. A publish to a queue that does not exist threw `PublishReturnException`.

## Check your own service in ten minutes

**1. Ask the broker (3 minutes).** Run this twice, a minute apart. For another virtual host, add `-p <name>`:

```bash
rabbitmqctl list_queues name type policy arguments messages_ready messages_unacknowledged consumers
```

| What you see | What it means |
|---|---|
| `consumers` is 0 | [The consumer stopped](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#stopped) |
| `messages_unacknowledged` never goes back to 0 in a quiet moment | [A handler threw or hangs](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html) |
| No `dead-letter-exchange` in `arguments` or in the policy (`rabbitmqctl list_policies`) | [Failed messages can be deleted](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#lost) |
| Messages in a dead-letter queue that nobody knew about | Each one is work that was not done. Add an alert |

**2. Read your code (4 minutes).** Find every place that talks to RabbitMQ:

```bash
grep -rnE --include='*.cs' 'Basic(Publish|Consume|Ack|Nack|Reject|Qos)Async|CreateChannelAsync' .
```

- `CreateChannelAsync()` without options, on a channel that publishes: confirms are off.
- `BasicPublishAsync` with only an exchange, a routing key and a body: not mandatory and not persistent.
- `BasicConsumeAsync` with autoAck `true`: a crash loses messages.
- `BasicConsumeAsync` above the line that attaches `ReceivedAsync`: the first message can arrive [before there is a handler](https://groups.google.com/g/rabbitmq-users/c/D0KKSt881w8) (from RabbitMQ's mailing list).
- `BasicAckAsync` before the database commit, or in a `finally`: a failed message is lost.
- A `catch` that ends without an ack, nack or reject: the message stays unacked.
- A handler that never uses `ea.CancellationToken`: [it can hold up the reconnect](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#hanging-handler).

**3. Break one handler (3 minutes).** On your own machine, stop in the debugger after the database commit and before the ack. Kill the process and start it again. The message comes back. Is the order there once, and did the customer get one email? If not, [start with this fix](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

## The same bugs in public code

- [Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html): failed messages acked and lost, an outbox that never re-sends, no publisher confirms, and a handler that removes stock twice, each shown with a failing test.
- [evolutionary-architecture-by-example](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html): the MassTransit outbox bug above, reproduced, plus an unregistered consumer and a service without an outbox, both found by reading.
- [modular-monolith-with-ddd](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html): an inbox that stalls after a partial publish, one bad message blocking the rest, and two instances processing the same rows. Found by reading the code, not run. It uses an in-memory bus, not RabbitMQ.

More guides: [MassTransit reliability in .NET](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html), [Kafka in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html), [testing distributed failure with Testcontainers](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html) (with Kafka), and [the full checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

## Your next step

Take the one consumer where a second run costs money, and do [the ten-minute check](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#ten-minutes) on it. If something looks wrong and you are not sure, [send me that consumer](https://hunggithubuser.github.io/reliable-backend/review.html#free). The first look is free, and you get a written answer within 3 working days.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
