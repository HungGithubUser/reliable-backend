# MassTransit reliability in .NET: what the tests showed

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-23
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html
- Summary: A guide to MassTransit reliability in .NET with RabbitMQ: Publish when the broker is down, the outbox, consumer crashes and redelivery, retries, poison messages, dead letters and the EF Core inbox, with Wolverine's durable outbox as a comparison. Each article is backed by tests.

Duong Quang Hung · 17 December 2026 · A guide to the MassTransit articles on this site · [the tests](https://github.com/HungGithubUser/reliable-orders)

I wanted to know what MassTransit actually does when RabbitMQ restarts, a consumer is cut off mid-message or a message keeps failing, so I tested it. This page groups those articles by the question they answer, with Wolverine's durable outbox as a comparison. Articles that make a measured claim link the tests behind them, in [reliable-orders](https://github.com/HungGithubUser/reliable-orders). The summaries below repeat what each article measured, under the conditions it states; the details and limits are in the articles.

## Start here

1. [Publish after SaveChanges with the bus outbox](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html): the event is silently dropped. The fix is to swap two lines.
2. [A RabbitMQ restart mid-message runs the handler twice](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html): what that means for your side effects.
3. [Poison messages, retry and redelivery](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html): how a retry policy holds up the queue or multiplies handler calls.

## Publishing when the broker is down, and the outbox

- [MassTransit Publish when RabbitMQ goes away](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html): with MassTransit 8.5 and RabbitMQ 4.1, Publish without a token never threw (pending 150+ s when the broker was frozen). A publish cancelled at 5 s was delivered in 4 of 4 freezes with the default heartbeat, 1 of 4 with a 10 s heartbeat and 0 of 4 restarts, and with a 10 s heartbeat one completed publish was delivered twice.
- [A MassTransit outbox bug worth checking for](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html): with the bus outbox, Publish after `SaveChangesAsync` silently drops the event, reproduced on MassTransit 8.3.2 and 8.5.13 against real PostgreSQL. Found in evolutionary-architecture-by-example, with an unregistered consumer and a service without an outbox.
- [When an outbox publish fails: mark it done, stop, or retry and park](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html): on PostgreSQL 17 with MassTransit in-memory, marking the row processed lost a message after a one-off failure; stopping left 3 messages stuck behind a poison one; naive retry-then-park parked 2 healthy messages during an outage.
- [EshopModularMonoliths' outbox, reviewed](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html): a hand-written outbox that publishes through MassTransit. On PostgreSQL 17, one failed publish left all 5 rows unprocessed and the next pass sent 3 duplicates; two processors whose passes overlapped delivered 20 checkouts 40 times.
- For comparison, [Wolverine's durable outbox when RabbitMQ is down](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html): with WolverineFx 7.1.1, during a 20 s broker outage the durable outbox committed 200 orders and delivered all 200 within 5.1 s. Buffered sending dropped the oldest 100 without an error, and Inline lost a lone message after 3 background retries.

## Consumer crashes and redelivery

- [MassTransit consumer, RabbitMQ outage mid-message](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html): with MassTransit 8.5.13 on RabbitMQ 4.1, when the connection closed before the ack, from a broker restart or a 5-second heartbeat timing out during a freeze, the ack failed and both messages ran again (4 side effects for 2 messages). A 20-second freeze with the default heartbeat caused no duplicates in that test.

## Retries, poison messages and dead letters

- [MassTransit poison messages on RabbitMQ](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html): with MassTransit 8.5.13 on RabbitMQ 4.1, the defaults sent a failing message to the `_error` queue after one call. At concurrency 1, `Interval(3, 1 s)` delayed every message behind it by at least 3 s; delayed redelivery plus retry ran the handler 6 times but kept the queue moving; without the delayed-exchange plugin the endpoint stopped consuming.
- [The quorum queue delivery limit](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html): on RabbitMQ 4.1.8 and 4.4.2, a message whose consumer closes its channel, aborts its connection or rejects with requeue is delivered 21 times, then dropped, or dead-lettered with reason `delivery_limit`. A MassTransit consumer cut off mid-message lost the message after 21 tries, with no `_error` entry.

## The inbox and duplicates

- [MassTransit EF Core inbox, measured](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html): on RabbitMQ and PostgreSQL, a redelivery, or the same MessageId sent 3 times, called the consumer once. After the duplicate detection window (30 min by default, 3 s in the test), or with a new MessageId, it ran twice.
- [MassTransit EF Core inbox, concurrent duplicates](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html): two or three copies of one MessageId at the same time ran the consumer once, but without a retry each losing copy failed with 23505 or 40001 and went to _error.
- [Idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html): every reliable pipeline delivers some messages twice, so the handler has to make duplicates harmless. If you turn on MassTransit's inbox, check whether it stores the processed id in the same transaction as your handler's writes.

## What to check in your own code

- Every `Publish` gets a token with a deadline, and a cancellation or timeout is treated as "maybe delivered": retry the same message with the same `MessageId`, set explicitly on the publish (a plain second `Publish` gets a new id).
- With the bus outbox, every publish outside a consumer happens before the `SaveChangesAsync` that should carry it, and every service that changes state and publishes uses the outbox.
- Side effects are idempotent: a unique constraint on a processed-message key, written in the same transaction as the side effect, and the message id passed as the idempotency key to external APIs that take one.
- In-memory retry is short, seconds not minutes; exceptions that will never succeed are on `Ignore`; and you have multiplied retries by redeliveries before shipping the policy.
- The delayed-exchange plugin is checked on every node, or at startup, before you rely on delayed redelivery.
- Every quorum queue has a dead-letter exchange: `_error` catches exceptions, not a consumer that dies or loses its connection before the ack.
- The inbox's `DuplicateDetectionWindow` is set from your real redelivery horizon, and a business key with a unique constraint covers retries that come with a new MessageId.
- There are alerts on the error queue depth and on the age of the oldest unpublished outbox row.

## Checking your own service

The questions behind all of these, in one list: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html). For a second pair of eyes on a real service: [the reliability review](https://hunggithubuser.github.io/reliable-backend/review.html). The broker side is in [RabbitMQ in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html), and the database side in [EF Core and PostgreSQL reliability in .NET](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
