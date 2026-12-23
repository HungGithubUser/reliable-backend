# MassTransit Publish when RabbitMQ goes away: it waits, a cancelled publish may still arrive, and one success can deliver twice

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-23
- Tested: Measured with a RabbitMQ Testcontainers test; Tested with MassTransit 8.5 and RabbitMQ 4.1 across a restart and a frozen broker
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html
- Summary: Tested with MassTransit 8.5 and RabbitMQ 4.1 across a restart and a frozen broker: Publish without a token never threw (pending 150+ s when frozen); a publish cancelled at 5 s was delivered in 4 of 4 freezes with the default heartbeat, 1 of 4 with a 10 s heartbeat and 0 of 4 restarts; with a 10 s heartbeat one completed publish was delivered twice.

Duong Quang Hung · 17 December 2026 · Measured with [a RabbitMQ Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/RabbitMqPublishOutageTests.cs)

An outbox relay, or any code that publishes after a database commit, has to decide what a failed publish means. The [strategies I tested earlier](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html) assumed two things: a failure shows up as an exception, and a failed publish was not delivered. With MassTransit on RabbitMQ, neither held when the broker went away.

The test runs MassTransit 8.5.13 against a real RabbitMQ 4.1 container, with default settings unless stated. Three outages:

- **Broker restart:** `rabbitmqctl stop_app`, then `start_app` 10 seconds later. This stops the RabbitMQ application while its Erlang node keeps running, and closes all connections.
- **Broker frozen:** `docker pause`. The TCP connection stays open and nothing answers, as in a hung VM or some network partitions.
- **Broker frozen, 10-second heartbeat:** the same freeze, with `h.Heartbeat(10)` on the host. The default heartbeat is 60 seconds.

During each outage, two publishes start at the same moment: one without a cancellation token, and one with a 5-second token. A consumer records what arrives. [The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/RabbitMqPublishOutageTests.cs) is in reliable-orders. Each scenario ran four times with the new test, and the plain frozen case five more times with an earlier version.

## The results

|  | Publish, no token | Publish, 5 s token |
|---|---|---|
| Broker restart (10 s) | Waited, completed after the restart (13.0 to 20.7 s). Delivered once. | Cancelled at 5.0 s. Not delivered (0 of 4). |
| Broker frozen | Still pending at 150 s, no exception. Completed the moment the broker resumed. Delivered once. | Cancelled at 5.0 s. **Delivered anyway** (4 of 4). |
| Frozen, 10 s heartbeat | Still pending at 60 s, no exception. **Delivered twice** (4 of 4). | Cancelled at 5.0 s. Delivered in 1 of 4 runs. |

## 1. Without a token, Publish waits for the broker

In no scenario did a publish without a token throw.

- Across the restart, it waited and went through once the broker was back. That is helpful.
- Against a frozen broker, it waited for at least 150 seconds, the longest window I ran.
- With a 10-second heartbeat, it still had not failed after 60 seconds.

MassTransit has no publish timeout of its own. Its RabbitMQ host settings cover the connection, not a publish. Its own tests bound a publish by passing a `CancellationToken`, and that is the tool to use. The underlying RabbitMQ client's heartbeat should eventually declare a silent connection dead. As the 10-second case shows, that did not make the publish fail; it went on waiting for a new connection.

A relay that publishes inside a database transaction (as in the [EshopModularMonoliths review](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html)) holds its transaction, its row locks and a pooled connection for as long as that lasts.

## 2. A cancelled publish may or may not be delivered

The 5-second publish was cancelled in every run. Whether its message arrived depended on the outage:

- always, after the plain freeze;
- once in four runs, with the 10-second heartbeat;
- never, across the restart.

When the broker is frozen, the client has already written the message to the socket, and the broker's network stack accepts the bytes. When the broker resumes, it reads them. AMQP has no way to take a published message back, so cancelling only stops the caller from waiting for the confirmation. It cannot unsend.

So a cancelled or timed-out publish means *unknown*, not *failed*. A relay that retries it may deliver it twice. One that marks it as failed ([strategy 1](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html)) may record a failure for a message that was delivered.

## 3. A publish that "completed" once was delivered twice

With the 10-second heartbeat, the publish without a token completed once, after the broker resumed. Its message reached the consumer twice in all four runs. In at least one run neither copy was flagged as a broker redelivery. So the message was published twice, most likely once on the old connection and again after MassTransit reconnected. The caller saw a single successful `Publish`.

This is ordinary at-least-once behaviour, but it is worth seeing once: duplicates do not need a crash or a retry in your code.

## What to do in a relay or publisher

- **Always pass a token with a deadline** to `Publish`, for example a `CancellationTokenSource` with a 10-second timeout linked to the host's stopping token. A cancellation at shutdown is just as "unknown" as one from the timeout.
- **Treat cancellation and timeouts as "maybe delivered".** Retry the same message with the same `MessageId`, which you have to set yourself (`Publish(message, ctx => ctx.MessageId = id, token)`; a plain second `Publish` gets a new id), and make consumers [idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). The test produced duplicates without any retry of mine.
- **Do not count these as message failures.** They are broker-level failures. In a retry-then-park relay, counting them parks healthy messages, as [that post measured](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html).
- **Keep database transactions short.** If the relay holds locks while publishing, a frozen broker holds them too. Claiming rows with a lease, longer than the publish deadline, avoids that.
- **Alert on the age of the oldest unpublished row.** A hung publish produces no error to alert on.

## What this test does not cover

- One version pair (MassTransit 8.5.13, RabbitMQ 4.1). I did not run the default 60-second heartbeat past 150 seconds.
- `docker pause` keeps the TCP connection accepting bytes. A partition that drops packets behaves differently for writes; in that case, a cancelled publish is less likely to have reached the broker.
- Publisher confirms are on by default in MassTransit's RabbitMQ transport. With them off, a publish can "complete" without the broker having the message. See [publisher confirms](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html).
- Delivery order is not measured. MassTransit consumers run concurrently by default, so the order the test's consumer recorded says nothing about queue order.

The database side of the same problem, a COMMIT that times out and commits anyway, is in [Npgsql when PostgreSQL stops answering](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html). More: [the RabbitMQ .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

The Kafka version of this test: [Confluent.Kafka ProduceAsync when the broker freezes](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html).

The consumer side: [a MassTransit consumer when RabbitMQ goes away mid-message](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html) (measured: the handler runs twice if the connection closes before the ack).

The same broker outage with Wolverine instead of MassTransit: [durable outbox vs Inline vs Buffered](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html), measured.

Part of the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).

Correction, 23 December 2026: the advice to retry with the same id now says that you have to set `MessageId` yourself, because a plain second `Publish` gets a new one. The description now gives the cancelled publish as delivered in 4 of 4 freezes with the default heartbeat and 1 of 4 with a 10 s heartbeat, as the table always did.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
