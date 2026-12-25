# RabbitMQ in .NET, tested: where messages get lost, duplicated or stuck

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html
- Summary: Messages missing, processed twice or looping in RabbitMQ? Find the symptom, read the one-line answer, then open the test and the fix for .NET.

Duong Quang Hung · 17 December 2026 · A guide to the RabbitMQ articles on this site · [the tests](https://github.com/HungGithubUser/reliable-orders)

What do you see in your .NET service? Find the symptom, read the one-line answer, and open the post for the test and the fix.

- [**Messages are missing**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#lost): a publish without confirms, a consumer with autoAck, or a queue without a dead-letter exchange.
- [**Messages are processed twice**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#twice): the handler finished, but its ack never reached the broker.
- [**The queue is stuck, slow, or one message loops**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#stuck): the consumer never came back after a reconnect, a handler threw without a nack, or a nack used `requeue: true`.
- [**You are setting up a new queue**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#settings): the settings that matter most, in one table.

The posts use RabbitMQ.Client 7 and MassTransit. Posts that make a measured claim link their tests, in [reliable-orders](https://github.com/HungGithubUser/reliable-orders), run against a real broker with Testcontainers. Several answers differ between RabbitMQ versions, so check yours first.

## Messages are missing

- [The publish succeeded, but the message is not in the queue](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html): without publisher confirms, 20 publishes to a full queue all succeeded and 10 messages vanished. Confirms report those if the queue uses `reject-publish`, as in the test. By default a full queue [drops its oldest messages](https://www.rabbitmq.com/docs/maxlength#overflow-behaviour) instead, and no publish fails (from the docs). A message that no queue is bound for also needs `mandatory: true`.
- [A consumer crash lost messages](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html): with autoAck the broker had pushed all 10 messages, and none came back. With manual acks and prefetch 5, exactly the 5 held messages came back, flagged Redelivered.
- [A message disappeared after about 20 tries](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html): a quorum queue on RabbitMQ 4.0 or later delivers a message 21 times by default, then drops it. A dead-letter exchange keeps it. Make the dead-letter queue a quorum queue too: a classic one lost the message when a broker restart was the last failure.
- [The order was saved, but its event was never published](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html): saving and publishing are two writes. An outbox makes them one transaction. It also covers an outage: RabbitMQ.Client reconnects by itself, but [does not keep messages you publish while the connection is down](https://www.rabbitmq.com/client-libraries/dotnet-api-guide), and does not retry a first connection that fails (from the docs, not in my tests).
- [The MassTransit outbox does not send the event](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html): with the bus outbox, a `Publish` after `SaveChangesAsync` outside a consumer is silently dropped, on MassTransit 8.3.2 and 8.5.13. Publish first, then save.

## Messages are processed twice

- [RabbitMQ restarted while a handler was running](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html): the ack failed and the handler ran again. A 20-second freeze with the default heartbeat caused no duplicate. Measured with MassTransit.
- [A handler ran longer than the consumer timeout](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html) (30 minutes by default): the broker gives the message to another consumer. The time a message waits in the prefetch counts too. RabbitMQ 4.4 cancelled the consumer, and its late ack raised no error (with a prefetch above 1 the channel can still close); 4.1 checked once a minute and closed the whole channel.
- [Whatever the cause](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html): each of these ends in a duplicate unless the handler makes it harmless. Insert the message id in the same transaction as the change.

## The queue is stuck, slow, or one message loops

- **The consumer never came back after a reconnect**: use RabbitMQ.Client 7.3.0 or later. Before that, one reconnect that was accepted but never answered could [stop automatic recovery](https://github.com/rabbitmq/rabbitmq-dotnet-client/issues/1871) without a recovery error event. In [this test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/StuckReconnectTests.cs), 7.3.1 recovered and 7.2.2 was still not consuming after 75 seconds (RabbitMQ 4.1, 5 of 5 runs each). In local runs, 7.2.2 was still not consuming after 10 minutes (3 of 3). With RabbitMQ 4.4.2, watched for 75 seconds, the result was the same (5 of 5).

  In your health check, test `connection.IsOpen`, `channel.IsOpen` and `consumer.IsRunning`. If one stays false, dispose the old connection and open a new one, and keep trying while the broker is down. If the broker closed only the channel, [automatic recovery does not reopen it](https://www.rabbitmq.com/client-libraries/dotnet-api-guide): also fix the error that closed it.

- [The consumer looks healthy but gets no messages](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html): a handler that throws leaves its message unacked until the channel closes, and with prefetch 1 that stalls the consumer. Catch the exception and nack with `requeue: false`.

- [A failing message comes back at once, again and again](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html): a nack with `requeue: true` is a loop, and from RabbitMQ 4.3 the delivery limit no longer stops it (confirmed on 4.3.9 and 4.4.2; 4.2.9 still stops it). Use a dead-letter exchange. For delayed retries, use [the one built into quorum queues](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html#built-in-retry) from 4.3 (requeue with reject, not nack), and a wait queue on older brokers and classic queues.

- [PRECONDITION_FAILED after adding a dead-letter exchange](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html): you cannot add arguments to an existing queue. Set the exchange with a policy.

- [MassTransit `Publish` hangs while the broker is down](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html): without a cancellation token it never threw. Pass a token with a deadline, and treat a cancelled publish as "maybe delivered".

- [The queue grows, and a higher prefetch does not help](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html): by default the .NET client [runs one handler at a time](https://www.rabbitmq.com/client-libraries/dotnet-api-guide) per channel, and the other messages wait in its memory. To run more, set `consumerDispatchConcurrency` in `CreateChannelOptions`, with a prefetch at least as high. Handlers must then be thread-safe, and you lose the processing order.

- [Publishing became slow with confirms](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html): awaiting each confirm on a classic queue capped at 2,000 to 4,100 messages a second, and batches of 100 were 14 to 17 times faster. A classic queue confirms without an fsync ([4.1.8 source](https://github.com/rabbitmq/rabbitmq-server/blob/v4.1.8/deps/rabbit/src/rabbit_msg_store.erl#L1473)). A quorum queue waits for one, and awaiting each confirm took [1.3 to 3.8 times as long](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/PublisherConfirmTests.cs).

- [When to retry, and when to give up](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html): retry only what a later attempt can fix, wait longer each time, then park the message where someone looks at it. The examples use Kafka.

## The settings that matter most

They do not replace an idempotent handler.

| Setting (default) | Set it to | Otherwise |
|---|---|---|
| Publisher confirms and tracking, in `CreateChannelOptions` (off) | Both on, and a `CancellationToken` with a timeout on each publish: the client sets none, so a broker with a [memory or disk alarm](https://www.rabbitmq.com/docs/alarms) can hold the caller until the alarm ends. In my test on RabbitMQ 4.1, a publish without a token waited until I ended a memory alarm after 3 minutes (the disk alarm is from the docs). Treat a timeout as "maybe stored": in the same test the message was stored when the alarm ended, but it was lost if the connection was closed before that. Publish it again with the same message id, so that [the consumer can skip a duplicate](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). Await the publishes in batches if you need speed | A rejected publish looks like a success |
| `mandatory` on a publish (`false` unless you pass it) | `true`, or an alternate exchange | A message that no queue is bound for is confirmed and dropped |
| `Persistent` in `BasicProperties` (off) | `true`, on a durable queue. Quorum queues [store every message on disk](https://www.rabbitmq.com/docs/quorum-queues) anyway | A broker restart [discards the message](https://www.rabbitmq.com/docs/queues), also from a durable classic queue (from the docs, not in my tests) |
| `autoAck` | `false`, and ack after the work is committed | A crash loses what the consumer had received |
| Prefetch (0, unlimited) | An explicit number. It is the most messages one consumer sends back in a crash. RabbitMQ's guidance is 100 to 300; 1 is the most careful | A slow consumer collects a large backlog in memory |
| `requeue` on a nack | `false` | A message that always fails loops at full speed (a quorum queue on 4.0 to 4.2 drops it at the delivery limit) |
| Dead-letter exchange (none) | One for every work queue; by policy if the queue exists | Rejected messages, and those over the delivery limit, are deleted |
| Consumer timeout (30 minutes) | Well above your slowest handler times the prefetch, per queue. From RabbitMQ 4.3 only quorum queues have one | The message goes to another consumer while the first still works |

## Reviews of real codebases

- [Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html): failed messages acked and lost, an outbox that never re-sends, no publisher confirms, and a handler that removes stock twice, each shown with a failing test.
- [evolutionary-architecture-by-example](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html): the MassTransit outbox bug above, reproduced, plus an unregistered consumer and a service without an outbox, both found by reading.
- [modular-monolith-with-ddd](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html): an inbox that stalls after a partial publish, one bad message blocking the rest, and two instances processing the same rows. Found by reading the code, not run. It uses an in-memory bus, not RabbitMQ.

## Checking your own service

To break the broker and the database on purpose in your own tests, see [testing distributed failure with Testcontainers](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html) (with Kafka).

The questions behind all of these, in one list: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html). For a second pair of eyes on a real service: [the reliability review](https://hunggithubuser.github.io/reliable-backend/review.html). More on MassTransit is in [MassTransit reliability in .NET](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html), and the Kafka side in [Kafka in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
