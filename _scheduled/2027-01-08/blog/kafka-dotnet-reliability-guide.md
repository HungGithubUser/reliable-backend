# Kafka in .NET, tested: where messages get lost, duplicated or stuck

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html
- Summary: A guide to Kafka reliability in .NET with Confluent.Kafka: outbox and producing, keys and partitions, offsets, rebalances, slow handlers, transactions and the database behind the consumer, each article backed by tests against a real broker.

Duong Quang Hung · 17 December 2026 · A guide to the Kafka articles on this site · [the tests](https://github.com/HungGithubUser/reliable-orders)

This page collects everything on this site about running Kafka from .NET with Confluent.Kafka, grouped by where the problem happens. Every article that makes a measured claim links the tests behind it, in [reliable-orders](https://github.com/HungGithubUser/reliable-orders), running against a real broker with Testcontainers. The one-line summaries below repeat what each article measured; the details, limits and caveats are in the articles themselves.

## Getting messages into Kafka

- [The outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html): saving to the database and publishing are two writes, and without an outbox one of them can be lost. A plain ASP.NET Core, Npgsql and Confluent.Kafka implementation, with tests.
- [The outbox relay that silently skips messages](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html): a relay that reads "id > last seen id" loses rows that commit late, because sequence order is not commit order in PostgreSQL. Three fixes, each tested.
- [One relay at a time with an advisory lock](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html): a lock taken on a pooled connection outlived its using block, and a leader that lost its lock connection kept publishing next to the new one.
- [From 170 to 4,000 messages a second with one line](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html): awaiting each `ProduceAsync` pays the 5 ms default `linger.ms` per message.
- [Polling vs LISTEN/NOTIFY](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html): a committed row waits 106–110 ms (median) for a 200 ms polling relay, about 1 ms with LISTEN/NOTIFY, and the ceiling it puts on commits.
- [Polling relay vs Debezium](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html): what each costs a .NET team to run.
- [Kafka transactions](https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html): aborted messages are hidden from `read_committed` consumers but not `read_uncommitted`, and one unfinished transaction held back every later message on its partition until the broker timed it out.

## Keys, partitions and order

- [Ordering with Kafka in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html): where messages get reordered between your database and your consumer, and how to design so order matters less.
- [Adding partitions breaks per-key ordering](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html): going from 3 to 6 partitions moved 508 of 1,000 keys, and librdkafka's default partitioner and the Java-compatible murmur2 option disagree on 839 of them.

## Consuming: offsets, rebalances and slow handlers

- [When a consumer commits offsets](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html): Confluent.Kafka's defaults can commit a message that was never processed; committing every message capped a consumer at 2,400–3,000 messages a second.
- [A new consumer group skips messages by default](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html): with `auto.offset.reset` left at `latest`, a new group skipped everything written before it looked up its start offset.
- [A slow handler gets the same message processed twice](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html): a handler that outran `max.poll.interval.ms` lost its partition to a second instance; pausing the whole assignment fixed it, pausing one partition skipped 4 of 20 messages.
- [Retry in place, pause the partition or use a retry topic](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html): one message that failed four times held up every partition of its consumer for 8 s with a blocking retry, and a retry topic let 25 or 26 newer events for the same key pass it.
- [Consumer memory on a backlog](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html): with the defaults a consumer that was behind queued 65 MB outside the managed heap and the process grew by 96 to 97 MB; `queued.max.messages.kbytes=4096` cut that to 6.4 MB, and slowed a fast handler until `fetch.queue.backoff.ms` was lowered too.
- [Cooperative-sticky rebalancing](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html): what changes in your handlers, and why a rolling switch from the eager default leaves the new pods idle.
- [Static membership (group.instance.id)](https://hunggithubuser.github.io/reliable-backend/blog/kafka-static-membership-group-instance-id-dotnet.html): a restarted consumer caused no rebalance, but one that never came back held its partitions for 45 to 48 s at the default session timeout.
- [BackgroundService consumers](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html): one unhandled exception stopped the whole host with exit code 0, and a message being handled at shutdown was left uncommitted when `ShutdownTimeout` ran out first.
- [Per-key parallel consumers](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html): running different keys in parallel while each key stays in order and only safe offsets are committed.
- [Idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html): every reliable pipeline delivers some messages twice, so the handler has to make duplicates harmless.

## The database behind the consumer

- [Lost updates in parallel handlers](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html): 19 of 20 reservations lost with read-modify-write in EF Core, none with an atomic update.
- ["The connection pool has been exhausted"](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html): holding a connection across a slow call failed 20 of 30 handlers; making the call outside the connection served all 30.
- [PostgreSQL as a job queue](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html): with a naive claim each job ran 5 to 8 times on average; `FOR UPDATE SKIP LOCKED` ran each once with all 8 workers busy.
- [Which Npgsql errors are transient](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html), and what to retry.

## Checking your own service

All of these come back to a short list of questions about where a message can be lost, duplicated or stuck: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html). If you would rather have someone go through a service with you, that is what [the reliability review](https://hunggithubuser.github.io/reliable-backend/review.html) is.

The RabbitMQ side is in [RabbitMQ in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html).

New: [ProduceAsync when the broker freezes](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html). A duplicate without idempotence, and a NotPersisted timeout whose message was in the topic.

Measured: [Confluent.Kafka Commit when the broker freezes](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html).

Measured: [one undeserializable message in a Confluent.Kafka consumer](https://hunggithubuser.github.io/reliable-backend/blog/kafka-poison-message-deserialization-error-dotnet.html). Catch-and-continue drops it, a crash skips it or blocks the partition, a dead-letter topic keeps it.

Measured: ['Broker: Message size too large' in Confluent.Kafka](https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html). The client rejected a value of 999,958 bytes before it contacted any broker, and the broker one of 1,048,510 bytes, with the same error.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
