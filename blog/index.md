# Blog

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/
- Summary: What an AI does to orders and payments when it is wrong, slow or repeated, tested. Also Kafka, RabbitMQ, EF Core and PostgreSQL in .NET, by symptom.

What an AI does to orders and payments when it is wrong, slow or repeated: tested, with the code. Below that: .NET backend problems, by symptom.

## AI that writes to real systems

- Tested[The repair of the wrong AI order, measured on 30 new emails: 4 wrong orders became 1, but 5 of 36 correct orders now go to a person](https://hunggithubuser.github.io/reliable-backend/blog/ai-order-entry-repair-measured-dotnet.html) 1 Jan 2027
- Tested[The order service said OK but saved nothing. One AI model saw "0 orders" and still told the customer "your order is in" in 3 of 6 runs; with an error from code in 0 of 6](https://hunggithubuser.github.io/reliable-backend/blog/ai-said-order-is-in-zero-orders.html) 28 Dec 2026
- Interactive[Try it: an AI reads nine order emails. Switch one check off and see what gets entered](https://hunggithubuser.github.io/reliable-backend/blog/try-ai-order-emails.html) 26 Dec 2026
- Tested[An AI in front of an old order system, broken 10 ways: one wrong order passed every check, and a timeout without protection gave two orders](https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html) 25 Dec 2026
- Tested[Four Claude models wrote one payment service. With one wrong line in the request, Opus charged twice in 5 of 6 versions; with the real rules in 0 of 6](https://hunggithubuser.github.io/reliable-backend/blog/claude-models-double-charge.html) 26 Dec 2026
- Tested[30 AI-written versions of one booking and payment service, tested: 14 charged the customer twice](https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html) 23 Dec 2026
- No code[Your AI feature must work with an older system: hire, firm, contractor or nobody? A table, published prices and five questions to ask](https://hunggithubuser.github.io/reliable-backend/blog/forward-deployed-engineer-or-integration-contractor.html) 26 Dec 2026
- Career[Forward deployed engineer for .NET developers: of 262 adverts, 215 name Python and one names C#](https://hunggithubuser.github.io/reliable-backend/blog/dotnet-forward-deployed-engineer.html) 25 Dec 2026
- Open data[262 forward deployed engineer adverts in one list: 82% name Python. Filter it or download the CSV](https://hunggithubuser.github.io/reliable-backend/blog/fde-adverts-data.html) 26 Dec 2026
- Claude Code[Claude Code + Jira: from ticket to pull request, with approval steps](https://hunggithubuser.github.io/reliable-backend/blog/claude-code-jira-ticket-to-pr.html) 25 Dec 2026

**Does your AI write to a real system?** Send me the one file that does it and I reply in writing within 3 working days, free. [How it works](https://hunggithubuser.github.io/reliable-backend/forward-deployed.html#free) · [All services and prices](https://hunggithubuser.github.io/reliable-backend/en.html)

## .NET backends: lost, repeated and stuck messages

Most examples are runnable in [reliable-orders](https://github.com/HungGithubUser/reliable-orders). Is this happening in your own system? Send me one consumer or handler: [how the free first look works](https://hunggithubuser.github.io/reliable-backend/review.html#free) · [One bug fixed, from $60](https://hunggithubuser.github.io/reliable-backend/bugfix.html)

Follow new posts by [RSS](https://hunggithubuser.github.io/reliable-backend/blog/feed.xml) or [email](https://docs.google.com/forms/d/e/1FAIpQLScuiLcnonIuQvZKvSSA7kplNu-5j4JjPg8kaNc-X67jQmnkmA/viewform) (one short email per new article, unsubscribe any time).

## Newest posts

- Tested[The repair of the wrong AI order, measured on 30 new emails: 4 wrong orders became 1, but 5 of 36 correct orders now go to a person](https://hunggithubuser.github.io/reliable-backend/blog/ai-order-entry-repair-measured-dotnet.html) 1 Jan 2027
- Kafka[One undeserializable message: dropped with lag 0, skipped by a crash, or 60 messages stuck behind it](https://hunggithubuser.github.io/reliable-backend/blog/kafka-poison-message-deserialization-error-dotnet.html) 31 Dec 2026
- Kafka[Exit code 139 and no exception: `ListConsumerGroupOffsetsAsync` killed the process in 5 of 5 runs](https://hunggithubuser.github.io/reliable-backend/blog/confluent-kafka-exit-code-139-listconsumergroupoffsets-dotnet.html) 30 Dec 2026
- MassTransit to Wolverine[Leaving MassTransit v8: Wolverine took over the queue, but not the rows in `OutboxMessage` or the messages in `_error`](https://hunggithubuser.github.io/reliable-backend/blog/migrate-masstransit-v8-to-wolverine-dotnet.html) 28 Dec 2026
- Tested[The order service said OK but saved nothing. One AI model saw "0 orders" and still told the customer "your order is in" in 3 of 6 runs; with an error from code in 0 of 6](https://hunggithubuser.github.io/reliable-backend/blog/ai-said-order-is-in-zero-orders.html) 28 Dec 2026

## A message was lost

- Kafka[The default offset settings can commit a message you never processed; `Commit` per message managed 1,600–3,500 msg/s](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html) 16 Dec 2026
- Kafka[SIGKILL mid-handler under auto-commit: the message was already committed, and lost](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html) 17 Dec 2026
- Kafka[A new consumer group skipped all 10 existing messages (default `auto.offset.reset`)](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html) 17 Dec 2026
- RabbitMQ[Without publisher confirms, 20 publishes succeed and 10 messages vanish](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html) 16 Dec 2026
- RabbitMQ[With `autoAck`, none of the 10 pushed messages came back after a consumer crash](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html) 17 Dec 2026
- RabbitMQ[Quorum queue delivery limit: 21 deliveries, then the message is dropped](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html) 17 Dec 2026
- Wolverine[RabbitMQ outage: Buffered sending dropped the oldest 100 of 200 messages without an error](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html) 17 Dec 2026
- MassTransit[With the bus outbox, Publish after SaveChanges silently drops the event](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html) 16 Dec 2026
- PostgreSQL[An outbox relay that reads "id > last seen id" loses rows that commit late, with no error](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html) 16 Dec 2026
- Redis Streams[A crashed consumer's message stays pending until `XAUTOCLAIM`](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html) 17 Dec 2026
- Kafka[One undeserializable message: dropped with lag 0, skipped by a crash, or 60 messages stuck behind it](https://hunggithubuser.github.io/reliable-backend/blog/kafka-poison-message-deserialization-error-dotnet.html) 31 Dec 2026
- Interactive[Crash map: enter your handler's steps and see what the customer gets if it stops after each one](https://hunggithubuser.github.io/reliable-backend/blog/crash-map.html) 24 Dec 2026
- MassTransit to Wolverine[Leaving MassTransit v8: Wolverine took over the queue, but not the rows in `OutboxMessage` or the messages in `_error`](https://hunggithubuser.github.io/reliable-backend/blog/migrate-masstransit-v8-to-wolverine-dotnet.html) 28 Dec 2026

## A message or job ran twice

- Any broker[Idempotent consumers: making at-least-once delivery safe](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) 15 Dec 2026
- Kafka[A 12 s handler with `max.poll.interval.ms` at 6 s: a second instance processed the same message](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html) 17 Dec 2026
- Kafka[Producer retries without idempotence: 50 successes, 52 messages in the partition](https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html) 17 Dec 2026
- Kafka[Frozen broker: `ProduceAsync` was still pending after 120 s and the message was written twice](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html) 17 Dec 2026
- Kafka[After a broker freeze `Commit` threw UnknownMemberId, and the message was sometimes processed twice](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html) 17 Dec 2026
- Kafka[SIGKILL mid-handler: with `StoreOffset` or `Commit` the message ran twice](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html) 17 Dec 2026
- RabbitMQ[A consumer crash with prefetch 5 requeues exactly the 5 held messages, flagged Redelivered](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html) 17 Dec 2026
- RabbitMQ[With a 5 s consumer timeout, RabbitMQ 4.4 redelivered after about 5 s, and the late ack raised no error](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html) 17 Dec 2026
- RabbitMQ[A message that keeps coming back is delivered 21 times before the delivery limit stops it](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html) 17 Dec 2026
- MassTransit[The connection closed before the ack: both messages ran again, 4 side effects for 2 messages](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html) 17 Dec 2026
- MassTransit[EF Core inbox: a duplicate after the detection window (30 min by default) ran the consumer twice](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html) 19 Dec 2026
- MassTransit[EF Core inbox: concurrent duplicates ran the consumer once, and each losing copy went to `_error`](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html) 21 Dec 2026
- Azure Service Bus[Lock renewal off: an 8-second handler on a 5-second lock ran 10 times](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html) 17 Dec 2026
- Hangfire[A job longer than the invisibility timeout (30 min by default) was started a second time](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html) 17 Dec 2026
- HttpClient[`AddStandardResilienceHandler` defaults: a 12 s server made 3 orders from one POST](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html) 17 Dec 2026
- EF Core[`EnableRetryOnFailure` against a frozen PostgreSQL: the retry doubled a row and reported success](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html) 17 Dec 2026
- Redis Streams[A consumer slower than the claim's min-idle-time gets its message processed twice](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html) 17 Dec 2026
- PostgreSQL[Job queue: a naive select-then-update ran each job 5 to 7 times](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html) 17 Dec 2026
- Azure Service Bus[Session lock lost: with two processors m1 runs twice and out of order](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-session-lock-lost-order-dotnet.html) 27 Dec 2026
- Interactive[Crash map: enter your handler's steps and see what the customer gets if it stops after each one](https://hunggithubuser.github.io/reliable-backend/blog/crash-map.html) 24 Dec 2026
- Tested[An AI in front of an old order system, broken 10 ways: one wrong order passed every check, and a timeout without protection gave two orders](https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html) 25 Dec 2026

## The consumer is stuck, slow or keeps failing

- Any broker[A message keeps failing in .NET: retry it, park it, replay it safely](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html) 15 Dec 2026
- RabbitMQ[RabbitMQ.Client 7.3.1: a throwing async handler leaves the message unacked, and prefetch 1 stalls the consumer](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html) 23 Dec 2026
- RabbitMQ[Consumer timeout: RabbitMQ 4.1 acted after 60 s and closed the whole channel](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html) 17 Dec 2026
- RabbitMQ[Dead-letter queues: setup, delayed retries, and the nack that keeps looping](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html) 16 Dec 2026
- MassTransit[Poison messages: `Interval(3, 1 s)` delayed every message behind it by at least 3 s](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html) 17 Dec 2026
- Kafka[One hung transaction held back all later messages on its partition for 17 s, with a 10 s timeout](https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html) 17 Dec 2026
- Npgsql["The connection pool has been exhausted": 20 of 30 parallel handlers failed after 3 s](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html) 17 Dec 2026
- Kafka[One undeserializable message: dropped with lag 0, skipped by a crash, or 60 messages stuck behind it](https://hunggithubuser.github.io/reliable-backend/blog/kafka-poison-message-deserialization-error-dotnet.html) 31 Dec 2026
- Kafka[Exit code 139 and no exception: `ListConsumerGroupOffsetsAsync` killed the process in 5 of 5 runs](https://hunggithubuser.github.io/reliable-backend/blog/confluent-kafka-exit-code-139-listconsumergroupoffsets-dotnet.html) 30 Dec 2026

## The broker or the database went down or froze

- MassTransit[Publish without a token on a frozen RabbitMQ never threw (pending 150+ s), and a cancelled publish was still delivered](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html) 17 Dec 2026
- Wolverine[20 s RabbitMQ outage: the durable outbox delivered 200 of 200, Inline and Buffered lost messages](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html) 17 Dec 2026
- Kafka[`ProduceAsync` on a frozen broker with a 10 s timeout: NotPersisted, yet the message was in the topic](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html) 17 Dec 2026
- Kafka[`Commit` blocked for the full 20, 60 or 90 s broker freeze](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html) 17 Dec 2026
- Npgsql[Frozen PostgreSQL: a 30-second command timeout takes 60 s, and a COMMIT that failed had committed](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html) 17 Dec 2026
- Npgsql[After a PostgreSQL restart: 1 of 20 sequential requests failed, and all 10 of a concurrent burst](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html) 17 Dec 2026
- EF Core[`EnableRetryOnFailure` against a frozen PostgreSQL: 23505 for a row that was saved](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html) 17 Dec 2026

## Shutdown, crash and deploy

- Kafka[Without `Close()`, the partition waited 44–47 s for the session timeout](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html) 17 Dec 2026
- .NET 10[One unhandled exception in a BackgroundService stopped the whole host with exit code 0](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html) 17 Dec 2026
- Kafka[Cooperative-sticky: a rolling switch fails with InconsistentGroupProtocol and the new pods sit idle](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html) 16 Dec 2026
- Hangfire[Graceful shutdown re-ran the job at once; a killed worker's job ran again after the invisibility timeout (30 min by default)](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html) 17 Dec 2026

## Outbox: save the data and publish the message together

- Kafka, PostgreSQL[The outbox pattern in .NET: complete code, tested by breaking it](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) 15 Dec 2026
- PostgreSQL[When a publish fails: marking the row processed lost a message, stopping left 3 stuck](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html) 17 Dec 2026
- PostgreSQL[The relay that silently skips messages: sequence order is not commit order](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html) 16 Dec 2026
- EF Core[`EnableRetryOnFailure` around an outbox transaction left 1 order and 2 outbox messages](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html) 17 Dec 2026
- Wolverine[Durable outbox: 200 orders committed during a 20 s RabbitMQ outage, all 200 delivered](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html) 17 Dec 2026
- MassTransit[Bus outbox: Publish after SaveChanges drops the event, on MassTransit 8.3.2 and 8.5.13](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html) 16 Dec 2026
- PostgreSQL[Relay latency: 106–110 ms median with 200 ms polling, about 1 ms with LISTEN/NOTIFY, which caps commits](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html) 16 Dec 2026
- PostgreSQL[Relay: polling vs Debezium, and when each is worth it](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html) 16 Dec 2026
- Kafka[`linger.ms = 0` made the outbox relay over 10 times faster](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html) 16 Dec 2026
- MassTransit to Wolverine[Leaving MassTransit v8: Wolverine took over the queue, but not the rows in `OutboxMessage` or the messages in `_error`](https://hunggithubuser.github.io/reliable-backend/blog/migrate-masstransit-v8-to-wolverine-dotnet.html) 28 Dec 2026

## Ordering and throughput

- Kafka[Partitions, keys and what "in order" really means](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html) 15 Dec 2026
- Kafka[Going from 3 to 6 partitions moved 508 of 1,000 keys](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html) 16 Dec 2026
- Kafka[Producer retries without idempotence reordered messages in 2 of 3 runs](https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html) 17 Dec 2026
- Kafka[Per-key parallel consumers: over 20x throughput without breaking order or losing offsets](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html) 16 Dec 2026
- Azure Service Bus[Session lock lost: with two processors m1 runs twice and out of order](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-session-lock-lost-order-dotnet.html) 27 Dec 2026

## Concurrent writes, locks and retries on PostgreSQL

- EF Core[20 concurrent handlers without a concurrency token: 19 of 20 updates vanish silently](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html) 16 Dec 2026
- EF Core[SERIALIZABLE gives 40001 instead of lost updates; retrying only the write still lost 19](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html) 18 Dec 2026
- Event sourcing[Optimistic concurrency: how two requests both "succeed" and break your data](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html) 15 Dec 2026
- Npgsql[What `IsTransient` covers, and a retry inside an aborted transaction that fails with 25P02](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html) 16 Dec 2026
- PostgreSQL[Leader election with an advisory lock: which connection holds it matters](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html) 17 Dec 2026
- PgBouncer[PgBouncer 1.26.1 in transaction mode: two instances both got one session advisory lock](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html) 17 Dec 2026
- PostgreSQL[Job queue: `FOR UPDATE SKIP LOCKED` ran each of 400 jobs once, 4 to 8 times faster](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html) 17 Dec 2026

## Guides: every post for one technology

- Kafka[Kafka in .NET, tested: where messages get lost, duplicated or stuck](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html) 17 Dec 2026
- RabbitMQ[RabbitMQ in .NET, tested: where messages get lost, duplicated or stuck](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html) 17 Dec 2026
- MassTransit[MassTransit reliability: what the tests showed](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html) 17 Dec 2026
- EF Core, PostgreSQL[EF Core and PostgreSQL reliability: what the tests showed](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html) 17 Dec 2026

## Code reviews and test methods

- Review[Microsoft's eShop: four ways a .NET RabbitMQ app loses or duplicates messages](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html) 16 Dec 2026
- Review[EshopModularMonoliths' outbox: two overlapping processors delivered 20 checkouts 40 times](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html) 17 Dec 2026
- Review[evolutionary-architecture-by-example: a MassTransit outbox bug worth checking for](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html) 16 Dec 2026
- Review[modular-monolith-with-ddd: what I would change in its outbox and inbox before production](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html) 16 Dec 2026
- Method[A one-week reliability review in five steps, and the seven findings it produced](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html) 15 Dec 2026
- Method[Fixing review findings: failing test first, then the smallest fix that holds](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html) 15 Dec 2026
- Testing[Testcontainers: freeze the broker, replay the duplicates, feed it poison](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html) 15 Dec 2026

## Not a developer? For founders and product owners

- No code[Customers charged twice? What to do today, step by step](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html) 23 Dec 2026
- No code[App down because everyone came at once? What to do in the next hour](https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html) 23 Dec 2026
- No code[Is the bug really fixed? Five questions to ask your developer](https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html) 23 Dec 2026
- No code[Paying for a backend review? Check these five things first](https://hunggithubuser.github.io/reliable-backend/blog/what-a-backend-review-should-find.html) 23 Dec 2026
- No code[Is AI-written code ready for production? 30 versions of one payment service, tested](https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html) 23 Dec 2026
- No code[Your AI feature must work with an older system: hire, firm, contractor or nobody? A table, published prices and five questions to ask](https://hunggithubuser.github.io/reliable-backend/blog/forward-deployed-engineer-or-integration-contractor.html) 26 Dec 2026
- Interactive[Try it: an AI reads nine order emails. Switch one check off and see what gets entered](https://hunggithubuser.github.io/reliable-backend/blog/try-ai-order-emails.html) 26 Dec 2026
