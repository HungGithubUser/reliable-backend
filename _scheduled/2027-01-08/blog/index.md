# Blog

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/
- Summary: Practical articles on reliable .NET backends: outbox, idempotency, Kafka, PostgreSQL, testing.

Practical notes on making .NET backends reliable. Every example is runnable in [reliable-orders](https://github.com/HungGithubUser/reliable-orders). Follow new posts by [RSS](https://hunggithubuser.github.io/reliable-backend/blog/feed.xml) or [email](https://docs.google.com/forms/d/e/1FAIpQLScuiLcnonIuQvZKvSSA7kplNu-5j4JjPg8kaNc-X67jQmnkmA/viewform) (one short email per new article, unsubscribe any time).

- [**Kafka consumer memory in .NET: why the pod grows on a backlog, and what queued.max.messages.kbytes costs, measured**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html)  
  8 January 2027 · A Confluent.Kafka consumer behind on a backlog queued 65 MB outside the managed heap and grew by 96 MB. Measured: the limits, and what lowering them costs.

- [**A failing message in a Kafka consumer in .NET: retry in place, pause the partition or use a retry topic, measured**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html)  
  6 January 2027 · One Kafka message fails four times. Measured in .NET: what a blocking retry, a paused partition and a retry topic cost the messages behind it, and their order.

- [**Kafka static membership in .NET (group.instance.id), measured: a rolling restart without a rebalance, and the 45–48 s catch**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-static-membership-group-instance-id-dotnet.html)  
  4 January 2027 · Measured with Confluent.Kafka: with group.instance.id a restarted consumer caused no rebalance, and without it a killed one stopped the group for 42 s. The catch: a static member that is gone holds its partitions for 45 to 48 s.

- [**Kafka 'Broker: Message size too large' in .NET: two limits, one error, and the broker may never have seen it**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html)  
  2 January 2027 · MsgSizeTooLarge in Confluent.Kafka, measured: the client rejects at 999,958 bytes, the broker at 1,048,510. Which limits to raise and what a relay must do.

- [**Kafka poison message in .NET, tested: catch-and-continue drops it, a crash skips it or blocks the partition, a dead-letter topic keeps it**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-poison-message-deserialization-error-dotnet.html)  
  31 December 2026 · One undeserializable Kafka message in a .NET consumer, tested: dropped with lag 0, skipped by a crash, or 60 messages stuck. Plus the dead-letter fix.

- [**EF Core and Npgsql round trips at 100 ms latency: your own transaction turns 1 into 4**](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-npgsql-round-trips-latency-toxiproxy-dotnet.html)  
  29 December 2026 · Counted with Toxiproxy: an EF Core SaveChanges is 1 round trip, 4 inside your own transaction, 7 with two calls. A new Npgsql connection is 4 to 5.

- [**Azure Service Bus session lock lost in .NET: stalls and out-of-order messages**](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-session-lock-lost-order-dotnet.html)  
  27 December 2026 · Tested with Azure.Messaging.ServiceBus 7.21.0: a slow handler can stall a session, and with two processors m1 runs twice and out of order.

- [**Claude Code + Jira: from ticket to a green PR, with a human on every outward step**](https://hunggithubuser.github.io/reliable-backend/blog/claude-code-jira-ticket-to-pr.html)  
  25 December 2026 · A Claude Code skill that takes a Jira ticket to a green PR. The agent runs the loop; you approve every push, comment and merge. Example repo included.

- [**Is AI-written code ready for production? 30 versions of one payment service, tested**](https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html)  
  23 December 2026 · 30 AI-written versions of one booking and payment service, tested for overbooking, double charges and crashes. 29 passed. What the one failure shows, and what to check before release.

- [**Customers are charged or emailed twice: how to find out why**](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html)  
  23 December 2026 · A customer was charged twice or got the same email two times, and the log shows no errors. What to collect before anyone reads code, the likely causes, and a message to send your developer.

- [**It works in testing and breaks when everyone joins at once**](https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html)  
  23 December 2026 · Your app works when you try it and fails for a few minutes when many people use it at once. What to write down, the likely causes, and a message to send your developer.

- [**Is the bug really fixed? Ask for the test that failed before**](https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html)  
  23 December 2026 · A bug fix that looks fine may only have become rarer. Five things to ask your developer for, without reading code, starting with a test that failed before the fix.

- [**Paying for a backend review? Check these five things first**](https://hunggithubuser.github.io/reliable-backend/blog/what-a-backend-review-should-find.html)  
  23 December 2026 · Fixed-price code audit offers look alike. Five things to check in a sample report before you pay, with examples from a public review of Microsoft's eShop.

- [**RabbitMQ.Client 7: what happens to a message when your async handler throws**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html)  
  23 December 2026 · Tested with RabbitMQ.Client 7.3.1 on 4.1: a throwing handler leaves the message unacked, the channel open, and prefetch 1 stalls the consumer.

- [**MassTransit EF Core inbox, measured: concurrent duplicates run the consumer once, but the losing copy fails to _error**](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html)  
  21 December 2026 · I tested two and three copies of one MessageId arriving at the same time at MassTransit's EF Core inbox on RabbitMQ and PostgreSQL. The consumer ran once every time. Without a retry, each losing copy failed with 23505 or 40001 and went to _error.

- [**MassTransit EF Core inbox, measured: it drops duplicates inside the window, not after it or with a new MessageId**](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html)  
  19 December 2026 · I tested MassTransit's EF Core inbox on RabbitMQ and PostgreSQL. A redelivery, or the same MessageId sent 3 times, called the consumer once. After the duplicate detection window (30 min by default, 3 s in the test), or with a new MessageId, it ran twice.

- [**EF Core with SERIALIZABLE on PostgreSQL: 40001 instead of lost updates, and retries that work only if they repeat the read**](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html)  
  18 December 2026 · Tested with Npgsql EF Core 10 on PostgreSQL 17, 20 concurrent read-modify-write handlers on one row. Read committed lost updates; repeatable read and serializable failed with 40001 instead. Wrapping the whole unit in the retrying execution strategy gave the right total; retrying only the write still lost 19 updates, even at serializable.

- [**Hangfire with PostgreSQL: when a background job runs twice (killed worker, job longer than the invisibility timeout, shutdown, retries), measured**](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html)  
  17 December 2026 · Hangfire.Core 1.8.25 and Hangfire.PostgreSql 1.21.1, measured with Testcontainers. A killed worker's job ran again after the invisibility timeout (30 min by default), and graceful shutdown re-ran it at once. With sliding invisibility off (the Hangfire.PostgreSql default), a job running longer than the invisibility timeout (30 min by default; 10 s in the test) was started a second time while still running.

- [**Kafka consumer shutdown in .NET, tested: without Close() the partition stalled 44 s; a SIGKILL under auto-commit lost a message**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html)  
  17 December 2026 · A Confluent.Kafka consumer in a .NET 10 BackgroundService, sent real SIGTERM and SIGKILL. Without Close(), the partition waited 44–47 s for the session timeout, and with StoreOffset the next consumer got the message again even after a clean exit. When SIGKILL came mid-handler, auto-commit had already committed the message (lost), while StoreOffset and Commit ran it twice.

- [**Redis Streams consumer groups in .NET: a crashed consumer's message never comes back on its own, and one slower than the claim's min-idle-time is processed twice**](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html)  
  17 December 2026 · Tested with StackExchange.Redis 3.5.15 on Redis 8.12.2: an unacked message stays in the dead consumer's pending list until XAUTOCLAIM, delivery counts grow without limit with no dead-letter, and a slow consumer's XACK can return 1 after another consumer claimed it.

- [**Wolverine's durable outbox when RabbitMQ is down: 200 of 200 delivered, and what Inline and Buffered sending lose**](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html)  
  17 December 2026 · Measured with WolverineFx 7.1.1, PostgreSQL and RabbitMQ: during a 20 s broker outage the durable outbox committed 200 orders and delivered all 200 within 5 s. Buffered sending dropped the oldest 100 without an error. Inline lost a lone message after 3 background retries. After a crash, another node sent the first 100 after 59 to 70 s and all 200 after 69 to 79 s.

- [**HttpClient AddStandardResilienceHandler and POST: an order per attempt, and a timeout for orders that were created**](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html)  
  17 December 2026 · Measured with Microsoft.Extensions.Http.Resilience 11.1.0 against Kestrel. With the defaults, a 12 s server made 3 orders from one POST and the caller got a 30 s TimeoutRejectedException; a 503 after commit made 4. DisableForUnsafeHttpMethods gave 1 order but still a failure to the caller. An Idempotency-Key checked only at the start created 2 orders; unique at commit gave 1 order and a 200.

- [**Azure Service Bus peek-lock in .NET: with lock renewal off, a slow handler ran 10 times and was dead-lettered**](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html)  
  17 December 2026 · With lock renewal off, an 8-second handler on a 5-second Service Bus lock ran 10 times (two at once with MaxConcurrentCalls 4) and could never complete; the message was dead-lettered as MaxDeliveryCountExceeded. With the default 5-minute renewal it ran once. Measured with Azure.Messaging.ServiceBus 7.21 and the emulator.

- [**MassTransit poison messages on RabbitMQ: in-memory retry holds the consumer, redelivery multiplies handler calls, and without the delayed-exchange plugin the endpoint stalls**](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html)  
  17 December 2026 · Measured with MassTransit 8.5.13 on RabbitMQ 4.1: the defaults send a failing message to the _error queue after one call. At concurrency 1, Interval(3, 1 s) delayed every message behind it by at least 3 s. Delayed redelivery plus retry ran the handler 6 times but kept the queue moving. Without the plugin the endpoint stopped consuming.

- [**RabbitMQ quorum queue delivery limit in .NET: 21 deliveries, then dropped, and the MassTransit messages it drops without a fault or _error entry**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html)  
  17 December 2026 · Measured on RabbitMQ 4.1.8 and 4.4.2: a consumer that closes its channel, aborts its connection or rejects with requeue gets the message 21 times, then it is dropped, or dead-lettered with reason delivery_limit. Nack with requeue counted on 4.1 but looped forever on 4.4. A MassTransit consumer cut off mid-message lost the message after 21 tries, with no _error entry.

- [**The Npgsql connection pool after a PostgreSQL restart: one failed request, or one per busy connection**](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html)  
  17 December 2026 · Measured with Npgsql 10: after a restart, the pool handed out a dead connection without a round trip to the server, then emptied itself after the first failure. 1 of 20 sequential requests failed, all 10 of a concurrent burst failed, and EF Core's EnableRetryOnFailure hid every failure for these reads.

- [**Npgsql through PgBouncer transaction pooling: two lock holders, leaked SETs and another client's query result**](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html)  
  17 December 2026 · Tested with Npgsql 10 and PgBouncer 1.26.1 in transaction mode: two instances both got one session advisory lock, a SET reached another client, Npgsql's default reset released someone else's lock, and with max_prepared_statements=0 a prepared command returned another client's result.

- [**Confluent.Kafka Commit when the broker freezes: it blocked for the whole outage, and UnknownMemberId does not say whether the offset was saved**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html)  
  17 December 2026 · Tested with Confluent.Kafka 2.16 against a frozen broker: Commit blocked for the full 20, 60 or 90 s freeze. After freezes longer than the session timeout it either threw UnknownMemberId, with the offset sometimes saved and sometimes not (message processed twice), or returned normally and the group stalled another 45 s.

- [**EF Core EnableRetryOnFailure against a frozen PostgreSQL: a silent duplicate insert, and errors for rows that were saved**](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html)  
  17 December 2026 · Tested with Npgsql EF Core 10: when PostgreSQL froze during SaveChanges, the retry doubled a row with a database-generated key and reported success; with a client key it threw 23505 for a row that was saved. ExecuteInTransaction with verifySucceeded got it right.

- [**MassTransit consumer, RabbitMQ outage mid-message: if the connection closes before the ack, the handler runs twice**](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html)  
  17 December 2026 · Measured with MassTransit 8.5.13 on RabbitMQ 4.1: when the connection closed before the ack, from a broker restart or a 5-second heartbeat timing out during a freeze, the ack failed and both messages ran again (4 side effects for 2 messages). A 20-second freeze with the default heartbeat caused no duplicates in this test.

- [**Kafka producer retries without idempotence: 50 successes, 52 messages, reordered in 2 of 3 runs**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html)  
  17 December 2026 · Tested with Confluent.Kafka 2.16 against a frozen broker: with enable.idempotence=false (the default), all 50 ProduceAsync calls reported success once, but the partition held 52 messages and replayed 0,1 after 1 in 2 of 3 runs; with idempotence on it held 50, in order.

- [**Confluent.Kafka ProduceAsync when the broker freezes: a NotPersisted timeout that was persisted, and a duplicate without idempotence**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html)  
  17 December 2026 · Tested with Confluent.Kafka 2.16 on .NET 10 against a frozen broker: with default settings ProduceAsync was still pending after 120 s and the message was written twice; with a 10 s timeout it threw Local_MsgTimedOut with status NotPersisted, yet the message was in the topic; a cancelled ProduceAsync was also delivered.

- [**Npgsql when PostgreSQL stops answering: a 30-second timeout that takes 60 seconds, and a COMMIT that failed but committed**](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html)  
  16 December 2026 · Measured with Npgsql 10 against a frozen PostgreSQL 17: with default settings a command fails after Command Timeout plus twice Timeout (60 s), because of the cancel request; a COMMIT that timed out on the client was committed on the server, and the error is marked transient, so retry policies run the transaction again.

- [**MassTransit Publish when RabbitMQ goes away: it waits, a cancelled publish may still arrive, and one success can deliver twice**](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html)  
  16 December 2026 · Tested with MassTransit 8.5 and RabbitMQ 4.1 across a restart and a frozen broker: Publish without a token never threw (pending 150+ s when frozen); a publish cancelled at 5 s was delivered in 4 of 4 freezes and 0 of 4 restarts; with a 10 s heartbeat one completed publish was delivered twice.

- [**When an outbox publish fails: mark it done, stop, or retry and park (tested)**](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html)  
  16 December 2026 · Outbox relay strategies against a transient failure, a poison message and a broker outage, on PostgreSQL 17 with MassTransit in-memory: marking the row processed lost a message after a one-off failure; stopping left 3 messages stuck behind a poison one; naive retry-then-park parked 2 healthy messages during an outage.

- [**EshopModularMonoliths' outbox, reviewed: one failed publish resends the batch, overlapping replicas send it twice**](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html)  
  17 December 2026 · A reliability review of the Basket outbox in mehmetozkaya/EshopModularMonoliths, tested on PostgreSQL 17: one failed publish left all 5 rows unprocessed and the next pass sent 3 duplicates; two processors whose passes overlapped delivered 20 checkouts 40 times; the consumer creates a new order per delivery. With a tested fix.

- [**EF Core EnableRetryOnFailure with an outbox transaction: the retry that writes an orphan message**](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html)  
  17 December 2026 · Tested on PostgreSQL 17 with a real dropped connection: EF Core's retrying strategy refuses explicit transactions, and wrapping the transaction in the strategy while reusing an injected DbContext left 1 order and 2 outbox messages, one for an order that never committed. A new context per attempt left 1 and 1.

- [**Leader election with a PostgreSQL advisory lock in .NET: which connection holds it matters**](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html)  
  17 December 2026 · Tested with Npgsql on PostgreSQL 17: an advisory lock taken on a pooled connection was still held after the using block until the connection was reused, and when the leader's lock connection was killed, a leader publishing through other connections kept writing next to the new leader for the rest of the test.

- [**BackgroundService message consumers in .NET 10: exceptions, startup and graceful shutdown, tested**](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html)  
  17 December 2026 · Tested on .NET 10: one unhandled exception stopped the whole host with exit code 0, blocking before the first await no longer delays startup, and a Kafka consumer stopped mid-message was left uncommitted and still in its group when ShutdownTimeout ran out before the handler finished.

- [**PostgreSQL as a job queue in .NET: FOR UPDATE SKIP LOCKED, measured**](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html)  
  17 December 2026 · Eight .NET workers claiming 400 short jobs from one PostgreSQL table: a naive select-then-update ran nearly every job 8 times; FOR UPDATE ran each once but one at a time, and 3 of 8 workers never got a job; FOR UPDATE SKIP LOCKED ran each once with every worker busy, 8 times faster. Tested on PostgreSQL 17.

- [**RabbitMQ in .NET, tested: where messages get lost, duplicated or stuck**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html)  
  17 December 2026 · A guide to RabbitMQ reliability in .NET with RabbitMQ.Client 7 and MassTransit: publisher confirms, outboxes, consumer crashes, prefetch, the consumer timeout, dead letters and reviews of real codebases, each backed by tests.

- [**Kafka in .NET, tested: where messages get lost, duplicated or stuck**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html)  
  17 December 2026 · A guide to Kafka reliability in .NET with Confluent.Kafka: outbox and producing, keys and partitions, offsets, rebalances, slow handlers, transactions and the database behind the consumer, each article backed by tests against a real broker.

- [**MassTransit reliability in .NET: what the tests showed**](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html)  
  17 December 2026 · A guide to MassTransit reliability in .NET with RabbitMQ: Publish when the broker is down, the outbox, consumer crashes and redelivery, retries, poison messages, dead letters and the EF Core inbox, with Wolverine's durable outbox as a comparison. Each article is backed by tests.

- [**EF Core and PostgreSQL reliability in .NET: what the tests showed**](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html)  
  17 December 2026 · A guide to EF Core, Npgsql and PostgreSQL reliability in .NET: lost updates and concurrency, retries and transient errors, connection pools and restarts, and queues, locks and the outbox on Postgres. Each measured claim is backed by tests against a real PostgreSQL.

- [**A new Kafka consumer group in .NET skips messages by default: auto.offset.reset, tested**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html)  
  17 December 2026 · Tested with Confluent.Kafka 2.16: with the default auto.offset.reset (latest), a new consumer group skipped all 10 existing messages, and even 10 written after it was told it owns the partition but before it looked up where to start. With earliest it got all 30.

- [**Kafka transactions in .NET: an unfinished transaction stalls read_committed consumers of its partition, tested**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html)  
  17 December 2026 · Tested with Confluent.Kafka 2.16 on a real broker: aborted messages are hidden by the default read_committed but returned by read_uncommitted, and one hung transaction held back all later messages on its partition, even non-transactional ones, until the broker timed it out (13 to 15 s with a 10 s transaction timeout).

- [**"The connection pool has been exhausted": Npgsql and parallel .NET message handlers, measured**](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html)  
  17 December 2026 · 30 parallel handlers, a pool of 10, a 5 s API call: holding the connection across the call failed 20 of 30 after 3 s with transient-flagged errors; making the call outside the connection served all 30 in 5 s; limiting concurrency took 15 s. Tested on PostgreSQL 17.

- [**RabbitMQ consumer timeout in .NET: tested on 4.1 and 4.4, and the late ack that raises no error**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html)  
  17 December 2026 · Tested with RabbitMQ.Client 7 and a 5 s x-consumer-timeout on a quorum queue: RabbitMQ 4.4 redelivered after about 5 s, cancelled the consumer, and the late ack raised no error; 4.1, which checks once a minute, acted after 60 s and closed the whole channel with PRECONDITION_FAILED.

- [**A slow Kafka handler in .NET gets the same message processed twice: max.poll.interval.ms, tested**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html)  
  17 December 2026 · Tested with Confluent.Kafka 2.16 on a real broker: with max.poll.interval.ms at 6 s, a 12 s handler lost its partition, a second instance processed the same message while the first was still working, and the first commit failed with UnknownMemberId. Pausing the whole assignment and polling fixed it; pausing only the message's partition silently skipped 4 of 20 messages.

- [**What a RabbitMQ consumer crash redelivers, and what autoAck loses: tested in .NET**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html)  
  17 December 2026 · Tested with RabbitMQ.Client 7 on a real broker: with manual acks and prefetch 5, a crash requeues exactly the 5 held messages, flagged Redelivered; with autoAck the broker pushed all 10 despite prefetch 5, and after the crash none came back. How to choose a prefetch.

- [**Lost updates in parallel .NET message handlers: measured with EF Core on PostgreSQL**](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html)  
  16 December 2026 · Twenty concurrent handlers reserve stock with EF Core: without a concurrency token 19 of 20 updates vanish silently; an xmin token with retries is correct but hit 84-86 conflicts in a forced worst-case burst; ExecuteUpdateAsync with the rule in WHERE is correct with none. Tested on PostgreSQL 17.

- [**Adding Kafka partitions breaks per-key ordering, and librdkafka's default partitioner is not Java's**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html)  
  16 December 2026 · Measured on a real broker with Confluent.Kafka 2.16 and 1,000 keys: going from 3 to 6 partitions moves 508 keys, a producer that was already running keeps the old mapping until its next metadata refresh, and the default CRC32 partitioner and the Java-compatible murmur2 option disagree on 839 keys. How to change partitions without losing order or messages.

- [**Kafka cooperative-sticky rebalancing in .NET: what changes in your handlers, and the rolling-deploy trap**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html)  
  16 December 2026 · Tested on a real broker with Confluent.Kafka 2.16: with the eager default a joining consumer revokes every partition, with CooperativeSticky only the ones that move. Handlers become incremental and get empty lists, and a rolling switch fails with InconsistentGroupProtocol: the new pods sit idle.

- [**Npgsql transient errors in .NET: what IsTransient really covers, and the two retry traps**](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html)  
  16 December 2026 · Tested on PostgreSQL 17 with Npgsql 10: deadlocks, serialization failures and killed connections are transient, a server statement_timeout is not, and a retried statement inside an aborted transaction fails with 25P02. Plus the commit that may have succeeded, and how to make retries safe.

- [**RabbitMQ publisher confirms in .NET: what an unconfirmed publish hides, and what confirms really cost**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html)  
  16 December 2026 · Tested on a real broker with RabbitMQ.Client 7: without confirms, 20 publishes to a full queue all succeed and 10 messages vanish; confirms don't catch unroutable messages; awaiting each confirm caps at about 2,500 msg/s, batches of 100 bring it back to 55,000+.

- [**A MassTransit outbox bug worth checking for: Publish after SaveChanges, found in evolutionary-architecture-by-example**](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html)  
  16 December 2026 · A reliability review of the MassTransit messaging in evolutionary-architecture-by-example. With the bus outbox, Publish after SaveChangesAsync silently drops the event: reproduced on MassTransit 8.3.2 and 8.5.13 against real PostgreSQL. Plus an unregistered consumer, a service without an outbox, and the fixes.

- [**What I would change in modular-monolith-with-ddd's outbox and inbox before production**](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html)  
  16 December 2026 · A reliability review of the outbox and inbox in kgrzybek/modular-monolith-with-ddd: the atomic outbox write is right, but a retry after a partial publish fails on the inbox primary key and stalls the module, one bad message blocks all behind it, and two instances process the same rows. With the fixes.

- [**RabbitMQ dead-letter queues in .NET: setup, delayed retries, and why requeue: true loops forever**](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html)  
  16 December 2026 · How to set up a RabbitMQ dead-letter queue in .NET with RabbitMQ.Client 7, add delayed retries with x-death counts, and avoid two traps confirmed on RabbitMQ 4.4: PRECONDITION_FAILED on existing queues, and requeue: true looping past the delivery limit.

- [**Kafka consumer offsets in .NET: the default can lose messages, Commit per message is slow, here is the fix**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html)  
  16 December 2026 · Confluent.Kafka's default stores the offset when Consume returns, so a crash can commit a message you never processed. Tested on a real broker: what EnableAutoOffsetStore=false and StoreOffset fix, the Seek trap, and Commit per message measured at 2,400–3,000 msg/s.
- [**Outbox relay in .NET: polling vs Debezium, and when each is worth it**](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html)  
  16 December 2026 · A polling relay in your .NET service or Debezium reading the PostgreSQL WAL: latency, commit order, WAL retention, snapshots, failover slots and what each costs a .NET team to run, with a checklist.
- [**Outbox relay latency in .NET: polling vs PostgreSQL LISTEN/NOTIFY, measured**](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html)  
  16 December 2026 · A polling outbox relay adds half its interval to every message. Measured in .NET with Npgsql and PostgreSQL 17: 108 ms median with 200 ms polling, under 1 ms with LISTEN/NOTIFY, and the cost: NOTIFY serializes commits, halving throughput at 32 concurrent writers.
- [**The outbox relay that silently skips messages: sequence ids and commit order in PostgreSQL**](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html)  
  16 December 2026 · A relay or projection that reads "id > last seen id" loses rows that commit late, with no error. Why sequence order is not commit order in PostgreSQL, and three fixes (unpublished rows, an xid8 and pg_snapshot_xmin watermark, the WAL), each proven with tests on PostgreSQL 17.
- [**Per-key parallel Kafka consumers in .NET: 25x throughput without breaking order or losing offsets**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html)  
  16 December 2026 · A Kafka consumer handles one message per partition at a time. How to run different keys in parallel in .NET with Confluent.Kafka while each key stays in order, commit only offsets that are safe, and drain in-flight work on rebalance, with tests on a real broker.
- [**One line took my .NET outbox relay from 170 to 4,000 Kafka messages a second**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html)  
  16 December 2026 · An outbox relay that awaits each Confluent.Kafka ProduceAsync pays librdkafka's default linger.ms of 5 ms per message. Measured in .NET: 170 msg/s with the default, about 4,000 with linger.ms=0, 12,000 to 46,000 pipelined, and the ordering catch that comes with pipelining.
- [**Four ways a .NET RabbitMQ app loses or duplicates messages, shown on Microsoft's eShop**](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html)  
  16 December 2026 · A reliability review of the messaging path in dotnet/eShop: failed messages acked and lost, an outbox that never re-sends, no publisher confirms, and a handler that removes stock twice. Each finding proven by a failing test, with the fix.
- [**Fixing reliability findings in a .NET Kafka service: failing test first, then the smallest fix that holds**](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html)  
  15 December 2026 · Three findings from a reliability review, fixed the way a fix sprint should: a test that fails for the right reason, the smallest change that makes it pass, and why the obvious alternatives were worse. Transient errors vs poison messages, the Seek that keeps a consumer from skipping a message, and one relay at a time with an advisory lock.
- [**How to review a .NET message-processing system for reliability: the method, the searches, and what it found in a real codebase**](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html)  
  15 December 2026 · A one-week reliability review in five steps, with the code searches that find most lost, duplicated and reordered messages, a severity scale, and the seven findings it produced in a service written to demonstrate good practice.
- [**Testing distributed failure in .NET with Testcontainers: freeze the broker, replay the duplicates, feed it poison**](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html)  
  15 December 2026 · Happy-path integration tests prove almost nothing about reliability. How to break real Kafka and PostgreSQL on purpose in xUnit tests, how to assert that something did not happen, and the bug these tests found in my own example code.
- [**Optimistic concurrency in event sourcing: how two requests both "succeed" and break your data**](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html)  
  15 December 2026 · The lost update is the oldest concurrency bug in business software, and event sourcing does not prevent it by itself. Expected versions, retrying the decision instead of the write, and the same idea in EF Core and Marten.
- [**Ordering with Kafka in .NET: partitions, keys and what "in order" really means**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html)  
  15 December 2026 · Kafka promises order, with conditions. Where messages get reordered between your database and your consumer, the .NET partitioner default that surprises Java teams, and how to design so that order matters less.
- [**Retries, backoff and dead letters in .NET: failing without losing messages**](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html)  
  15 December 2026 · A retry loop is the easiest reliability code to write and the easiest to get wrong. When to retry, how long to wait, when to give up, and how to build a dead-letter store someone can actually work with.
- [**Idempotent consumers in .NET: making at-least-once delivery safe**](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html)  
  15 December 2026 · Every reliable message pipeline delivers some messages twice. Here is how to make duplicates harmless in a .NET Kafka consumer, why a Redis "seen" cache is not enough, and where idempotency quietly breaks.
- [**The outbox pattern in .NET without a framework (and the 3 bugs it prevents)**](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html)  
  15 December 2026 · Your service saved the order but the event never reached Kafka. Here is a transactional outbox in plain ASP.NET Core, Npgsql and Confluent.Kafka, with tests.
