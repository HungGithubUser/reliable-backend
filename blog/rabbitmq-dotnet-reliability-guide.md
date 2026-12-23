# RabbitMQ in .NET, tested: where messages get lost, duplicated or stuck

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-23
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html
- Summary: A guide to RabbitMQ reliability in .NET with RabbitMQ.Client 7 and MassTransit: publisher confirms, outboxes, consumer crashes, prefetch, the consumer timeout, dead letters and reviews of real codebases, each backed by tests.

Duong Quang Hung · 17 December 2026 · A guide to the RabbitMQ articles on this site · [the tests](https://github.com/HungGithubUser/reliable-orders)

This page collects the articles on this site about RabbitMQ in .NET, with RabbitMQ.Client 7 and MassTransit, grouped by where a message can go missing. Articles that make a measured claim link the tests behind them, in [reliable-orders](https://github.com/HungGithubUser/reliable-orders), run against a real broker with Testcontainers. The one-line summaries repeat what each article found; the details and limits are in the articles.

## Publishing

- [Publisher confirms](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html): without confirms, 20 publishes to a full queue all succeeded and 10 messages vanished; confirms do not catch unroutable messages; awaiting each confirm on a classic queue capped at about 2,500 messages a second, batches of 100 brought it back above 55,000.
- [MassTransit's bus outbox and Publish after SaveChanges](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html): the event is silently dropped, reproduced on MassTransit 8.3.2 and 8.5.13.
- [The outbox pattern without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html): why saving and publishing need to be one write.

## Consuming

- [What a consumer crash redelivers](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html): with manual acks and prefetch 5, exactly the 5 held messages came back, flagged Redelivered; with autoAck the broker pushed all 10 and none came back.
- [A handler that throws](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html): with RabbitMQ.Client 7 and autoAck false, the message stayed unacked and was not redelivered while the channel stayed open; with prefetch 1 that one message stalled the consumer until the channel closed.
- [The consumer timeout](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html): on RabbitMQ 4.4 a slow consumer was cancelled after about 5 seconds and its late ack raised no error; on 4.1 the check ran once a minute and closed the whole channel.
- [Idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html): every redelivery above ends in a duplicate unless the handler makes it harmless.

## Failures, retries and dead letters

- [Dead-letter queues and delayed retries](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html): PRECONDITION_FAILED on existing queues, and nack with `requeue: true` looping past the delivery limit on RabbitMQ 4.3 and later, confirmed on 4.4.
- [Retries, backoff and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html): when to retry, how long to wait, and a dead-letter store someone can work with.
- [Testing distributed failure with Testcontainers](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html): breaking the broker and the database on purpose in tests.

## Reviews of real codebases

- [Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html): failed messages acked and lost, an outbox that never re-sends, no publisher confirms, and a handler that removes stock twice, each shown with a failing test.
- [evolutionary-architecture-by-example](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html): the MassTransit outbox finding above, plus an unregistered consumer and a service without an outbox.
- [modular-monolith-with-ddd](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html): an inbox that stalls after a partial publish, one bad message blocking the rest, and two instances processing the same rows.

## Checking your own service

The questions behind all of these, in one list: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html). For a second pair of eyes on a real service: [the reliability review](https://hunggithubuser.github.io/reliable-backend/review.html). The Kafka side is in [Kafka in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

New: [MassTransit Publish during a RabbitMQ restart and a frozen broker](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html), measured.

Measured: [what a MassTransit consumer does when RabbitMQ restarts or freezes mid-message](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html).

Measured: [the quorum queue delivery limit](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html) (21 deliveries, then dropped without a dead-letter exchange).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
