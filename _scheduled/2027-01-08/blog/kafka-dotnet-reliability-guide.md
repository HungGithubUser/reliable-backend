# Kafka in .NET, tested: where messages get lost, duplicated or stuck

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html
- Summary: Missing, repeated or out-of-order Kafka messages in .NET? Find the symptom, read the one-line answer, then open the test on a real broker and the fix.

Duong Quang Hung · 17 December 2026 · A guide to the Kafka articles on this site · [the tests](https://github.com/HungGithubUser/reliable-orders)

What do you see in your .NET service? Find the symptom, read the one-line answer, and open the post for the test and the fix.

- [**Messages are missing**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#lost): the offset was committed before the handler finished, a new group started at the end of the topic, or the event was never published.
- [**Messages are processed twice**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#twice): a slow handler, a producer retry, or a timeout that was taken for a failure.
- [**The consumer is stuck or stopped**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#stuck): a frozen broker, an open transaction, an unhandled exception, or a deploy without `Close()`.
- [**Messages arrive out of order**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#order): a changed partition count, two partitioners, or two outbox relays.
- [**It is too slow, or the pod's memory grows**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#slow): one wait per message, or a backlog that the client queues outside the managed heap.
- [**The database behind the consumer fails**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#database): lost updates, or "The connection pool has been exhausted".

Starting a new service? Go straight to [the settings that matter most](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#settings).

The posts use Confluent.Kafka. Every post that makes a measured claim links its tests, which run against a real broker with Testcontainers, and gives their limits.

## Messages are missing

- [A message was never handled after a crash](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html): with the default settings, the offset can be committed while your handler is still running. Set `EnableAutoOffsetStore = false`, call `StoreOffset` after the handler, and `Seek` back when it fails. Only adding `Commit` after the handler does not help: auto-commit is still on, and the message was lost in 5 of 5 runs.
- [The pod was killed in the middle of a message](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html): with the default settings, a SIGKILL during the handler lost the message. With the offset stored after the handler, or committed there with `EnableAutoCommit = false`, the next consumer got it again.
- [A new consumer group does not see the old messages](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html): a group without committed offsets starts at the end of the partition, because `auto.offset.reset` defaults to `latest`. Set `AutoOffsetReset = Earliest` if it must not miss anything.
- [A message cannot be deserialized](https://hunggithubuser.github.io/reliable-backend/blog/kafka-poison-message-deserialization-error-dotnet.html): catch-and-continue drops it, a crash skips it or blocks the partition. Send the raw bytes to a dead-letter topic, then commit.
- ["Broker: Message size too large"](https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html): two limits give this one error, so raise both. The client rejected a value of 999,958 bytes before it contacted any broker, and the broker one of 1,048,510 bytes.
- [The order was saved, but its event never reached Kafka](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html): saving and publishing are two writes, and a crash between them loses the event. Write it to an outbox table in the same transaction, and let a relay publish it.
- [The outbox relay skips a row](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html): a relay that reads "id > last seen id" loses rows that commit late, because sequence order is not commit order in PostgreSQL. Ask for unpublished rows instead.

## Messages are processed twice

- [A handler is slow](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html): when it outruns `max.poll.interval.ms`, a second instance gets the same message. Pause the whole assignment and keep polling; pausing only one partition skipped 4 of 20 messages.
- [The topic itself holds a message twice](https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html): after a broker freeze, 50 successful `ProduceAsync` calls left 52 messages. With `EnableIdempotence = true` there were 50, in order.
- [`ProduceAsync` timed out, so you sent it again](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html): the error said `NotPersisted`, but the message was in the topic. Treat a timeout as "maybe delivered", and retry with the same message id.
- [Whatever the cause](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html): a pipeline that loses nothing delivers some messages twice. Insert the message id in the same transaction as the change, and skip the message if the id is already there.

## The consumer is stuck or stopped

- [One message keeps failing: when to retry, and when to give up](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html): retry only what a later attempt can fix, wait longer each time, then park the message where someone looks at it, so that the partition can move on.
- [`Commit` hangs, or throws `UnknownMemberId`](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html): `Commit` has no timeout and blocked for the whole broker freeze, up to 90 seconds. After the exception, the offset may or may not be saved.
- [Some partitions stop, and the producers look healthy](https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html): one unfinished Kafka transaction holds back every later message on its partition for `read_committed` consumers, until the broker times it out. `read_uncommitted` consumers do not wait, but they also see aborted messages.
- [The whole service stopped, with exit code 0](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html): one unhandled exception in a `BackgroundService` stops the host. Up to .NET 10 the exit code is still 0, so some supervisors do not restart it.
- [The process died with exit code 139 and no exception](https://hunggithubuser.github.io/reliable-backend/blog/confluent-kafka-exit-code-139-listconsumergroupoffsets-dotnet.html): in Confluent.Kafka 2.0.2 to 2.16.0, `ListConsumerGroupOffsetsAsync` on an admin client can crash it while Kafka is starting. Read the offsets with `Consumer.Committed`.
- [Partitions wait after each deploy](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html): `Dispose` does not leave the group. Without `Close()` the partition waited 44 to 47 seconds, with it 2 seconds.
- [New pods get no partitions during a rolling deploy](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html): you cannot switch a running group from the default to cooperative-sticky that way. Stop every old consumer, wait until the group is empty, then start the new ones. A move from cooperative-sticky to `group.protocol=consumer` needs the same stop; from the default setting, a rolling deploy worked on Kafka 4.1.
- [Every restart rebalances the group](https://hunggithubuser.github.io/reliable-backend/blog/kafka-static-membership-group-instance-id-dotnet.html): with static membership (`group.instance.id`) a restarted consumer caused no rebalance. One that never came back held its partitions for 45 to 48 s at the default session timeout.
- [One failing message holds up the others](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html): a message that failed four times held up every partition of its consumer for 8 s with a blocking retry. A retry topic held up nothing, but 26 newer events for the same key were handled first.

## Messages arrive out of order

- [Events of one order swap places](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html): Kafka keeps order inside one partition only. Use the same key, publish and handle one after another per key, and let the consumer check a version.
- [It started after adding partitions, or next to a Java producer](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html): going from 3 to 6 partitions moved 508 of 1,000 keys. librdkafka's default partitioner and the Java-compatible murmur2 option disagree on 839 of them.
- [Two outbox relays publish at the same time](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html): a leader that lost its lock connection kept publishing next to the new one. Take the lock on its own connection, and do the relay's database work through it.

## It is too slow

- [The outbox relay stays under 200 messages a second](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html): awaiting each `ProduceAsync` pays the 5 ms default `linger.ms` per message. `LingerMs = 0` gave 2,400 to 5,400, depending on the machine.
- [The consumer stays at a few thousand messages a second](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html): a `Commit` per message capped it at 1,600–3,500. `StoreOffset` with a background commit does not wait for the broker.
- [One partition cannot keep up](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html): run different keys in parallel, keep each key in order, and commit only up to the lowest message still running.
- [The pod's memory grows on a backlog](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html): with the defaults, a consumer that was behind queued 65 MB outside the managed heap, and the process grew by 96 to 97 MB. `queued.max.messages.kbytes=4096` cut the queue to 6.4 MB, but slowed a fast handler until `fetch.queue.backoff.ms` was lowered too.
- [Events leave the outbox late](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html): the median wait was 106–110 ms with a poll every 200 ms, and about 1 ms with LISTEN/NOTIFY. But commits that notify run one at a time: about 1,000 a second on the test SSD, where 32 writers without the trigger reached 4,600 to 8,900.
- [Should Debezium replace the relay?](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html) Usually only if your team already runs Kafka Connect. The Debezium side comes from its documentation, not from a test.

## The database behind the consumer fails

- [Totals are wrong after a burst](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html): read-modify-write in EF Core lost 19 of 20 reservations. An atomic update lost none.
- ["The connection pool has been exhausted"](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html): holding a connection across a slow call failed 20 of 30 handlers. Making the call outside the connection served all 30.
- [Jobs in a PostgreSQL table run more than once](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html): with a plain select each job ran 5 to 7 times on average. `FOR UPDATE SKIP LOCKED` ran each once, with all 8 workers busy.
- [Which database errors should you retry?](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html) Those that Npgsql marks as transient. Retry the whole transaction, never one statement.

More of these are in [EF Core and PostgreSQL reliability in .NET](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

## The settings that matter most

Names are those of Confluent.Kafka and the .NET host. They do not replace an idempotent handler.

| Setting (default) | Set it to | Otherwise |
|---|---|---|
| `EnableAutoOffsetStore` (true) | `false`, and `StoreOffset` after the handler. Never store past a message that failed | A crash can skip the message being handled |
| `AutoOffsetReset` (latest) | `Earliest` for business events | A new group skips what is already in the topic |
| `MaxPollIntervalMs` (5 minutes) | Above your slowest handler, or pause the whole assignment and keep polling | A slow message is handled twice |
| `Close()` (not called by `Dispose`) | Call it in a `finally`. With `StoreOffset`, [call `Commit()` just before it](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do), in its own `try`/`catch`. Without the `Commit()`, the last message ran again in a rolling deploy | The partitions wait for the session timeout, 45 s by default |
| `ShutdownTimeout` (30 s) | Longer than your slowest handler, with a Kubernetes grace period longer than that | A deploy cuts the handler off |
| `EnableIdempotence` (false) | `true` | The client's own retries can duplicate and reorder |
| `MessageTimeoutMs` (5 minutes) | What the caller can wait, for example 10 to 30 s in a relay | A frozen or stopped broker holds the relay, and its transaction, that long |
| `LingerMs` (5 ms) | `0`, only on a producer that awaits each message | Each message waits 5 ms |
| `Partitioner` (CRC32) | `Murmur2Random` if Java also produces to the topic. A change on an existing topic moves keys | One key lands on two partitions |
| `MessageMaxBytes` (1,000,000) and the topic's `max.message.bytes` (1,048,588) | Your real maximum, with the topic a little higher. Raise the topic first | Large messages are rejected |
| `QueuedMaxMessagesKbytes` (65536) | Lower it when memory is tight, together with `FetchQueueBackoffMs` if the handler is fast | About 100 MB for each consumer that is behind, with messages of 1 KB or more |

## Checking your own service

A stuck or slow consumer often throws no error, so watch the consumer lag: how far the group is behind. Watch it [for each partition](https://www.confluent.io/learn/kafka-issues-production/), not only the total. Lag that grows on one partition while the others keep up points to a stuck message or a busy key. Lag does not show lost or duplicated messages. This is general advice, not one of my tests.

The questions behind the problems on this page, in one list: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html). For a second pair of eyes on a real service: [the reliability review](https://hunggithubuser.github.io/reliable-backend/review.html).

A worked example on one Kafka service: [a review in five steps and its seven findings](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html), [the fixes for three of them](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html), two with a failing test first, and [tests that break Kafka and PostgreSQL on purpose](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html).

The RabbitMQ side is in [RabbitMQ in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
