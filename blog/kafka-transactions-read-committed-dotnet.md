# Kafka transactions in .NET: an unfinished transaction stalls read_committed consumers of its partition, tested

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Tested with Confluent.Kafka 2.16.0 on Confluent Platform 7.7.1 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html
- Summary: One unfinished transaction held back every later message on its partition until it timed out: 17 s with a 10 s timeout. The default is 60 s.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Tested with Confluent.Kafka 2.16.0 on Confluent Platform 7.7.1 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaTransactionTests.cs)

Kafka transactions let a producer write several messages atomically: consumers see all of them or none. But what does a consumer see of a transaction that was aborted, or of one that never ends?

- **Unfinished transaction: `read_committed` consumers of that partition stop.** One hung transaction held back every later message on its partition, also from producers that use no transactions, until it timed out. With a 10-second timeout that took about 17 seconds. With the default of 60 seconds, expect a minute or more.
- **Aborted transaction: hidden by default in .NET, visible to others.** `read_committed` is the default in Confluent.Kafka and hides aborted messages. A `read_uncommitted` consumer, the default in Java, gets them and acts on events that were rolled back.

Transactions cover Kafka only: messages written to Kafka and consumer offsets. If you want a database write and a message to succeed together, you need an [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) and [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) instead.

The stall and the visible aborted messages can affect you if any producer of your topics sets a `TransactionalId`, even if your own service does not. [What helps](https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html#help): a stable `TransactionalId`, short transactions, a deliberate `transaction.timeout.ms`, and an alert on partitions that an open transaction holds back.

I tested both cases on a real broker. The hung-transaction test ran six times on GitHub's machines, the abort test twice after a fix described below.

## An unfinished transaction holds back the whole partition

A transactional producer calls `InitTransactions` and `BeginTransaction`, writes one message, and then hangs: no `CommitTransaction`, no abort, as a process stuck in a deadlock or a long GC pause would. Afterwards an ordinary, non-transactional producer writes five messages to the same partition. The transaction timeout is 10 seconds to keep the test short (librdkafka's default `transaction.timeout.ms` is 60 seconds).

```
  1.6s transactional producer wrote 1 message and hangs
  1.7s plain producer wrote 5 messages
  2.3s read_uncommitted got in-open-transaction, plain-1 ... plain-5
 18.6s read_committed got plain-1 ... plain-5
```

The read_uncommitted consumer got everything at once. The read_committed consumer got **nothing until the transaction timed out**, about 17 seconds after the hung write in this run. That includes the five messages that had nothing to do with any transaction.

Across six runs, the plain messages reached the read_committed consumer 16.9 to 17.4 seconds after the hung write. The transactional message was not delivered within the test window. The explanation is that the broker gave up on the hung transaction and aborted it (the test does not observe the abort itself).

### Why: read_committed stops at the oldest open transaction

The broker serves read_committed consumers only up to the last stable offset: the first offset of the oldest transaction on the partition that is still open. The consumer delivers in offset order, so it cannot skip past the undecided message to the ones behind it, whoever wrote them.

The seconds beyond the 10-second timeout fit the broker's periodic check for timed-out transactions (`transaction.abort.timed.out.transaction.cleanup.interval.ms`, 10 seconds by default). If that is the cause, the delay depends on when the next check comes: 10 to 20 seconds with this timeout. I measured the delay, not the cause.

### What it looks like in production

Committed offsets on some partitions stop moving while the producers of those partitions look healthy. That is hard to diagnose if you do not know one of them is transactional. Do not rely on the client's own lag number: for a read_committed consumer, [librdkafka's `consumer_lag`](https://github.com/confluentinc/librdkafka/blob/v2.16.0/STATISTICS.md) counts only up to the last stable offset, so the blocked messages are not in it.

## Aborted messages: hidden with read_committed, visible with read_uncommitted

A transactional producer writes five messages and aborts, then writes three and commits. Two consumers read the partition from the beginning:

```
read_committed:   committed-1, committed-2, committed-3
read_uncommitted: all 8, including aborted-1 ... aborted-5
```

librdkafka's `isolation.level` [defaults to `read_committed`](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md), so a Confluent.Kafka consumer hides aborted messages unless someone changed it (the tests set the level explicitly; the default is from the documentation).

The Java consumer's default is `read_uncommitted`. So Java services, Kafka Connect sinks and `kafka-console-consumer` read aborted data unless configured otherwise. If you use transactions, check every consumer of those topics, not only the .NET ones.

### Without a Flush, the abort test can pass for the wrong reason

In the first run, without a `Flush` before `AbortTransaction`, the read_uncommitted consumer saw only the three committed messages. The five had never reached the broker: `Produce` returns before anything is sent, and the abort came first and dropped them (librdkafka purges outstanding messages on abort; the test did not inspect the delivery reports).

So a test that checks "aborted messages are hidden" can pass because nothing was written. What caught it was the control case, the read_uncommitted consumer that should see them. The test now flushes before aborting, so the five are on the broker and hidden by the consumer, not by the producer.

## What helps

- **A stable `TransactionalId` per producer instance**, the same across restarts. A producer that crashed or hung, and is restarted with the same id, clears its open transaction on `InitTransactions` instead of leaving it to the timeout. I tested this with a killed and a frozen producer and the default 60-second timeout, 3 runs each: with the same id, the blocked messages arrived within a second of the restart. With a random id per start they waited for the timeout, about 60 seconds after the hung write. The frozen producer, woken later, could not commit any more (`Local_Fenced`). In autoscaled deployments a stable per-instance id needs something like StatefulSet ordinals.
- **Keep transactions short**, and never wait on external calls inside one. It lowers the odds of a hang, but if nobody restarts a hung producer, only the timeout ends its transaction.
- **Choose `transaction.timeout.ms` deliberately**: it is normally how long one stuck producer can stop every read_committed consumer of the partitions it wrote to.
- **Alert on a partition whose last stable offset stands still** while its high watermark is ahead, for longer than your longest transaction. Do not alert on committed offsets that stay behind the high watermark: the marker that ends a transaction takes an offset too, so that alert also fires on a quiet topic where everything is read. In .NET, set `StatisticsIntervalMs` and a `SetStatisticsHandler` on the consumer, and compare [`hi_offset` with `ls_offset`](https://github.com/confluentinc/librdkafka/blob/v2.16.0/STATISTICS.md) per partition (from the docs, not tested).

### Handle the three kinds of errors

- **`KafkaRetriableException`:** repeat the call.
- **`KafkaTxnRequiresAbortException`:** call `AbortTransaction`, go back to the input from before the transaction, and start again. Aborting without going back lost the input of that transaction.
- **Any other error from the transaction methods:** [dispose the producer](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#error-handling-1) and create a new one. If the producer was fenced, look for a second instance with the same id: the new producer fences that one in turn. Then start again from the group's committed offsets, or send the messages again with the same ids if there is no input topic. In a separate test, the message of a fenced producer never became visible to `read_committed` consumers, in 5 of 5 runs.

I tested one error of each kind, 3 runs each: a commit that timed out on a frozen broker, a message the broker refused, and a fenced producer. One retry is not enough: after the refused message, the next transaction needed an abort too. So repeat the abort and the retry, but with a limit: a message that the broker refuses every time would otherwise keep the loop going for ever.

### If a partition stays blocked long after the timeout

Look for a hanging transaction, one the broker no longer times out. [KIP-890](https://cwiki.apache.org/confluence/display/KAFKA/KIP-890%3A+Transactions+Server-Side+Defense) describes how it happens. In short: a message of a transaction reaches the broker after that transaction has ended, and opens a new one that nobody will end. Kafka 3.6 added a check against it; on Kafka 3.7 the check refused such a late message in 3 of 3 tries.

With the check switched off I could make a hanging transaction, and two commands of `kafka-transactions.sh` cleared it (both also need `--bootstrap-server`):

- `find-hanging --topic my-topic` (or `--broker-id`) prints the partition and the start offset. By default it only lists transactions older than 15 minutes; `--max-transaction-timeout` takes another limit, in minutes.
- `abort --topic my-topic --partition 0 --start-offset N` then let the `read_committed` consumers go on at once. Abort only what `find-hanging` lists.

### If you read from Kafka and write to Kafka

Then the consumer offsets belong in the transaction too. Set `EnableAutoCommit = false` and `AutoOffsetReset.Earliest`: by default, a crash before the first committed transaction [skips its input](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html). Then, instead of `consumer.Commit()` call `producer.SendOffsetsToTransaction` with the offsets to read next (`consumer.Position`) and `consumer.ConsumerGroupMetadata`, just before `CommitTransaction`.

The part that is easy to miss is the rebalance. End the open transaction before a rebalance takes the partitions: commit it in the revoked handler, abort it in the lost handler, as [Confluent's example](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/examples/ExactlyOnce/Program.cs) does. I tested this with 3,000 messages and the default eager assignor, 3 runs each. When a second consumer joined in the middle of a transaction, a consumer without these handlers wrote 11 to 125 messages twice, visible to `read_committed` and without any error. With the commit in the revoked handler there were none. After a lost session, a lost handler that did nothing gave 73 or 74 duplicates, and one that aborted gave none. Test your stop as well. In loops without transactions, [`Close()` sometimes hung](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do) with a revoked handler, when a new instance joined during the last handler.

## Checklist

- [ ]  No consumer of a transactional topic uses `read_uncommitted`, including Java consumers and Connect sinks, where it is the default.
- [ ]  Each transactional producer has a stable `TransactionalId`, unique per instance, reused across restarts.
- [ ]  `transaction.timeout.ms` is set knowing that it, plus the broker's periodic check, is how long a stuck producer normally stalls read_committed consumers.
- [ ]  Transactions contain only Kafka work, no external calls.
- [ ]  Tests of aborted messages include the control case (a read_uncommitted consumer sees them), so they cannot pass because nothing was written.

Related: [when a Kafka consumer commits offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
