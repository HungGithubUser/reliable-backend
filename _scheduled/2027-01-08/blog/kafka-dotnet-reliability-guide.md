# Kafka in .NET, tested: where messages get lost, duplicated or stuck

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2027-01-08
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html
- Summary: Missing, repeated or out-of-order Kafka messages in .NET? Find the symptom, read the one-line answer, then open the test on a real broker and the fix.

Duong Quang Hung · 17 December 2026 · A guide to the Kafka articles on this site · [the tests](https://github.com/HungGithubUser/reliable-orders)

What do you see in your .NET service? Find the symptom, read the one-line answer, and open the post for the test and the fix.

- [**Messages are missing**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#lost): the offset was committed before the handler finished, a new group started at the end of the topic, or the event was never published.
- [**Messages are processed twice**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#twice): a slow handler, a producer retry, or a timeout that was taken for a failure.
- [**The consumer is stuck or stopped**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#stuck): a frozen broker, an open transaction, an unhandled exception, a crash in the native client, or a deploy without `Close()`.
- [**Messages arrive out of order**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#order): a changed partition count, two partitioners, or two outbox relays.
- [**It is too slow, or the pod's memory grows**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#slow): one wait per message, or a backlog that the client queues outside the managed heap.
- [**The database behind the consumer fails**](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#database): lost updates, or "The connection pool has been exhausted".

Not sure which one it is? [One command tells you](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#lag). Want to know if your code is at risk? [Check it in ten minutes](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#checking-your-own-service).

## Three defaults to change first

With its default settings, Confluent.Kafka 2.16.0 can lose a message in a crash, write one twice, and skip what was in the topic before a new group started. No exception tells you.

```csharp
var consumerConfig = new ConsumerConfig
{
    BootstrapServers = servers,
    GroupId = "orders",
    // default true: a crash can lose one
    EnableAutoOffsetStore = false,
    // default latest: skips old messages
    AutoOffsetReset = AutoOffsetReset.Earliest,
};
var producerConfig = new ProducerConfig
{
    BootstrapServers = servers,
    // default false: can write twice
    EnableIdempotence = true,
};
```

The first setting needs one more line: call `consumer.StoreOffset(result)` when the handler is done. Without that call, nothing is committed. The whole loop, with errors and shutdown, is in [the offset commit post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html#the-short-answer). All other values are in [the settings table](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#settings).

**Does the service already run in production?** Check these first:

- **`EnableAutoOffsetStore`:** release it together with the `StoreOffset` call. With the setting alone, and no `Commit` in your code, the group commits nothing more, and each restart handles the same messages again.
- **`AutoOffsetReset`:** a partition with a committed offset does not change. A partition without one is read from the start, so old messages can cause old emails or bookings again. [The command below](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#lag) shows `-` for such a partition. A group that was stopped for more than 7 days can also have lost its offsets (the broker's default).
- **`EnableIdempotence`:** creating the producer fails if your code also sets `Acks` to something other than `All`, or `MaxInFlight` above 5. If the brokers are older than 2.8 and use ACLs, the producer also needs the `IdempotentWrite` permission.

These settings do not make a message arrive exactly once. Your handler still has to [accept the same message twice](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

## Not sure what is wrong? Ask Kafka where the group is

```bash
kafka-consumer-groups --bootstrap-server $BROKER \
  --describe --group my-group
```

In the Apache Kafka image the command is `/opt/kafka/bin/kafka-consumer-groups.sh`. Run it twice, at least 10 seconds apart, because the client commits only every 5 seconds by default.

| You see | It means |
|---|---|
| `LAG` is 0, but a message was never handled | The group has moved past it, or it was never published: see [missing messages](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#lost) |
| `CURRENT-OFFSET` is `-` | Nothing is committed on this partition, so `AutoOffsetReset` decides where the group starts: see [new consumer groups](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html) |
| "has no active members" | No consumer of this group is running: see [stopped consumers](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#stuck) |
| `CURRENT-OFFSET` stands still, and `LAG` grows or stays high | A consumer is there, but does not finish: a slow or failing handler, or an open transaction. In a normal loop, one slow message holds up every partition of that consumer. See [stuck consumers](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#stuck) |
| `CURRENT-OFFSET` moves, but `LAG` still grows | Producers are faster than your consumers. On one partition only: often a busy key. See [too slow](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#slow) |

This command does not show duplicates or a wrong order: see [processed twice](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#twice) and [out of order](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#order). I ran it with Kafka 3.9.1 and Confluent.Kafka 2.16.0 on a new group, a stopped consumer and a handler that was stuck.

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
- [One partition cannot keep up](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html): run different keys in parallel, keep each key in order, and commit only up to the lowest message still running. With a 5 ms handler, one partition went 21 to 22 times faster.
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

The names are those of Confluent.Kafka 2.16.0. I checked the defaults on 25 December 2026 in [the configuration list of librdkafka 2.16.0](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md), the C library inside it. `Close()` and `ShutdownTimeout` are not Kafka settings, but a deploy goes wrong without them.

| Setting | Default | Set it to | Why | Otherwise |
|---|---|---|---|---|
| Consumer: `EnableAutoOffsetStore` | true | `false`, and `StoreOffset` after the handler. Never store past a message that failed | By default, a message counts as done when `Consume` returns it | A crash can skip the message being handled |
| Consumer: `AutoOffsetReset` | latest | `Earliest` for business events. [Check a running group first](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#first) | It decides where to start when no offset is committed | A new group skips what is already in the topic |
| Consumer: `MaxPollIntervalMs` | 5 minutes | Above your slowest handler, or [pause the whole assignment and keep polling](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html#fix) | After this time without `Consume`, the group gives the partitions to another consumer. A higher value also means that a hung handler is noticed later | A slow message is handled twice |
| Consumer: `SessionTimeoutMs` | 45 s | Leave it | A dead consumer keeps its partitions this long | Lower: a short network fault can look like a dead consumer |
| Consumer: `IsolationLevel` | read_committed | Leave it | It hides messages of aborted transactions | `ReadUncommitted` acts on events that were rolled back |
| Consumer: `QueuedMaxMessagesKbytes` | 65536 (64 MB) | Lower it when memory is tight, together with `FetchQueueBackoffMs` if the handler is fast | The client [fetches messages ahead](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html), outside the managed heap | About 100 MB for each consumer that is behind, with messages of 1 KB or more |
| Shutdown: `Close()` | not called by `Dispose` | Call it in a `finally`. With `StoreOffset`, [call `Commit()` just before it](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do), in its own `try`/`catch` | It leaves the group at once. Without the `Commit()`, the last message ran again in a rolling deploy | The partitions wait for the session timeout, 45 s by default |
| Shutdown: `ShutdownTimeout` of the .NET host | 30 s | Longer than your slowest handler, with a Kubernetes grace period longer than that | The host stops waiting after this time | A deploy cuts the handler off |
| Producer: `EnableIdempotence` | false | `true` | The broker then recognises a retry of the client and drops the copy | The client's own retries can duplicate and reorder |
| Producer: `Acks` | all | Leave it, and set [`min.insync.replicas` to 2](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) on a topic with 3 replicas. Writes then stop while only one replica is in sync | The broker answers when all in-sync replicas have the message | `Leader` can lose messages when a broker dies. With idempotence on, creating the producer fails |
| Producer: `MessageTimeoutMs` | 5 minutes | What the caller can wait, for example 10 to 30 s in a relay. After a timeout, [the message may still be in the topic](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html) | `ProduceAsync` keeps trying this long before it fails | A frozen or stopped broker holds the relay, and its transaction, that long |
| Producer: `LingerMs` | 5 ms | `0`, only on a producer that awaits each message | The client waits this long for more messages to send together | Each message waits 5 ms |
| Producer: `Partitioner` | CRC32 of the key | `Murmur2Random` if Java also produces to the topic. A change on an existing topic moves keys | The Java producer uses another hash | One key lands on two partitions |
| Producer: `MessageMaxBytes`, and `max.message.bytes` of the topic | 1,000,000 and 1,048,588 | Your real maximum, with the topic a little higher. Raise the topic first | Both the client and the broker check the size, and [both give the same error](https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html) | Large messages are rejected |

The settings do not replace an idempotent handler.

## Four defaults that differ from Java

Most Kafka advice is written for the Java client. These four values are different in .NET, so a guide that says "this is on by default" can be wrong for you:

- **Idempotent producer** (`enable.idempotence`): on in Java, off in .NET.
- **Time until a send fails** (`delivery.timeout.ms`): 2 minutes in Java, 5 in .NET.
- **Partitioner:** murmur2 in Java, CRC32 in .NET. [The same key can land on two partitions](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html#java).
- **Aborted transactions** (`isolation.level`): a Java consumer sees their messages, a .NET consumer does not.

I read these in the source of the Java client 4.1.0 ([producer](https://github.com/apache/kafka/blob/4.1.0/clients/src/main/java/org/apache/kafka/clients/producer/ProducerConfig.java), [consumer](https://github.com/apache/kafka/blob/4.1.0/clients/src/main/java/org/apache/kafka/clients/consumer/ConsumerConfig.java)) and in librdkafka's list. The 4.x preview of Confluent.Kafka is a new client: check the values again before you move to it.

## Check your own code in ten minutes

**1. Find the version, and the call that can crash the process** (1 minute). Any version from 2.0.2 to 2.16.0 together with a hit for the call: read the offsets with `Consumer.Committed` instead, on a consumer with the same group id that never subscribes. On Windows, run these commands in Git Bash.

```bash
dotnet list package --include-transitive | grep Confluent.Kafka
grep -rn "ListConsumerGroupOffsetsAsync" --include="*.cs" .
```

**2. Find the settings** (2 minutes). The first command lists your consumers and producers, the second their settings. A setting that you do not find has its default value. A consumer with `EnableAutoCommit = false` and `Commit(result)` after the handler is safe too, but [slower](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#slow).

```bash
grep -rnE "(Consumer|Producer)Builder<" --include="*.cs" .
grep -rniE "enable\.?auto\.?(offset\.?store|commit)|auto\.?offset\.?reset|enable\.?idempotence" \
  --include="*.cs" --include="*.json" --include="*.y*ml" .
```

**3. Read one consumer loop** (3 minutes), and ask three questions:

- Is `StoreOffset` or `Commit` called only after the handler has finished?
- When a message fails, does the code `Seek` back or park the message? If it only logs the error and goes on, [the next success commits past it](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html#the-trap-a-success-after-a-failure-commits-past).
- Is `Close()` in a `finally`?

**4. Prove it** (4 minutes). On a test topic without other traffic, let the handler wait for 60 seconds. Start one consumer, wait until it has its partitions, and send one message. 15 seconds after the handler has started, while it still waits, run [the command from above](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#lag):

- **`LAG` is 0:** Kafka already counts the message as done. A crash now loses it.
- **`LAG` is 1 or `-`:** good. With `AutoOffsetReset = Earliest`, the message is read again after a crash.

I ran step 4 with Confluent.Kafka 2.16.0 and Kafka 3.9.1, 15 times for each case. With the default settings, `LAG` was 0 in 15 of 15 runs. With only a `Commit(result)` added after the handler, it was also 0 in 15 of 15 (with `AutoOffsetReset = Earliest`). With `EnableAutoOffsetStore = false` and `StoreOffset` after the handler, it was never 0: 1 in 12 runs, and `-` in the 3 runs where nothing had been committed before. The step looks only at the group, so it also works when a framework hides the client.

In production, [watch the lag of each partition](https://www.confluent.io/learn/kafka-issues-production/), not only the total. Lag that grows on one partition while the others keep up points to a stuck message or a busy key. Lag does not show lost or duplicated messages. This is general advice, not one of my tests.

## Your next step

**Do step 4 on your most important consumer.** If `LAG` is 0, copy [the tested loop](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html#the-short-answer) and do the step again. If you are not sure what you see, [send me that one consumer](https://hunggithubuser.github.io/reliable-backend/review.html#free): you get a written answer within 3 working days, for free.

For later: [the checklist with 40 questions like these](https://hunggithubuser.github.io/reliable-backend/checklist.html) · [a review of one Kafka service with seven findings](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html), [the fixes for three of them](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html) and [tests that break Kafka and PostgreSQL on purpose](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html) · [the paid reliability review](https://hunggithubuser.github.io/reliable-backend/review.html) · [the RabbitMQ guide](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html)

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
