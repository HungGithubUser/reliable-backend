# Kafka transactions in .NET: an unfinished transaction stalls read_committed consumers of its partition, tested

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-23
- Tested: Tested with Confluent.Kafka 2.16.0 on Confluent Platform 7.7.1 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html
- Summary: One unfinished transaction held back every later message on its partition until it timed out: 13 to 15 s with a 10 s timeout. The default is 60 s.

Duong Quang Hung · 17 December 2026 · Tested with Confluent.Kafka 2.16.0 on Confluent Platform 7.7.1 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaTransactionTests.cs)

Kafka transactions let a producer write several messages atomically: consumers see all of them or none. But what does a consumer see of a transaction that was aborted, or of one that never ends?

- **Unfinished transaction: `read_committed` consumers of that partition stop.** One hung transaction held back every later message on its partition, also from producers that use no transactions, until it timed out. With a 10-second timeout that took 13 to 15 seconds. With the default of 60 seconds, expect a minute or more.
- **Aborted transaction: hidden by default in .NET, visible to others.** `read_committed` is the default in Confluent.Kafka and hides aborted messages. A `read_uncommitted` consumer, the default in Java, gets them and acts on events that were rolled back.

This applies to you if any producer of your topics sets a `TransactionalId`, even if your own service does not. [What helps](https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html#help): a stable `TransactionalId`, short transactions, a deliberate `transaction.timeout.ms`, and an alert on offsets that stop moving.

I tested both cases with Confluent.Kafka 2.16 on a real broker (Confluent Platform 7.7), in [two tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaTransactionTests.cs). The hung-transaction test ran three times, the abort test twice after a fix described below.

## An unfinished transaction holds back the whole partition

A transactional producer calls `InitTransactions` and `BeginTransaction`, writes one message, and then hangs: no `CommitTransaction`, no abort, as a process stuck in a deadlock or a long GC pause would. Afterwards an ordinary, non-transactional producer writes five messages to the same partition. The transaction timeout is 10 seconds to keep the test short (librdkafka's default `transaction.timeout.ms` is 60 seconds).

```
  1.6s transactional producer wrote 1 message and hangs
  1.7s plain producer wrote 5 messages
  2.3s read_uncommitted got in-open-transaction, plain-1 ... plain-5
 15.8s read_committed got plain-1 ... plain-5
```

The read_uncommitted consumer got everything at once. The read_committed consumer got **nothing until the transaction timed out**, about 14 seconds after the hung write in this run. That includes the five messages that had nothing to do with any transaction.

Across three runs, the plain messages reached the read_committed consumer 15.0, 15.8 and 16.1 seconds into the test, with the hung write at about 1.6 seconds. The transactional message was not delivered within the test window. The explanation is that the broker gave up on the hung transaction and aborted it (the test does not observe the abort itself).

### Why: read_committed stops at the oldest open transaction

The broker serves read_committed consumers only up to the last stable offset: the first offset of the oldest transaction on the partition that is still open. The consumer delivers in offset order, so it cannot skip past the undecided message. One open transaction therefore blocks every message behind it on that partition, from every producer.

The few seconds beyond the 10-second timeout fit the broker's periodic check for timed-out transactions (`transaction.abort.timed.out.transaction.cleanup.interval.ms`, 10 seconds by default). I measured the delay, not the cause.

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

- **A stable `TransactionalId` per producer instance**, the same across restarts. librdkafka's reference says it lets a restarted producer make sure transactions from earlier instances have been finalized, and fences off zombie instances. So a producer that crashed or hung, and is restarted with the same id, clears its open transaction on `InitTransactions` instead of leaving it to the timeout (documented, not tested here). A random id per start, as in this test, does not. In autoscaled deployments a stable per-instance id needs something like StatefulSet ordinals.
- **Keep transactions short**, and never wait on external calls inside one. It lowers the odds of a hang, but if nobody restarts a hung producer, only the timeout ends its transaction.
- **Choose `transaction.timeout.ms` deliberately**: it is normally how long one stuck producer can stop every read_committed consumer of the partitions it wrote to.
- **If a partition stays blocked long after the timeout**, look for a hanging transaction, one the broker no longer times out. [KIP-890](https://cwiki.apache.org/confluence/display/KAFKA/KIP-890%3A+Transactions+Server-Side+Defense) describes how it happens; Kafka 3.6 added a check against it. `kafka-transactions.sh` has `find-hanging` (give it `--broker-id` or `--topic`) and `abort` for this (from the source code, not tested here).
- **Handle the three kinds of errors.** On `KafkaRetriableException`, repeat the call. On `KafkaTxnRequiresAbortException`, call `AbortTransaction`, go back to the input from before the transaction, and start again. On any other error from the transaction methods, [dispose the producer](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#error-handling-1) and create a new one (from the docs, not tested here).
- **Alert on committed offsets that stop moving**, or on a growing gap between a partition's high watermark and its last stable offset.

If your transactions also commit consumer offsets with `SendOffsetsToTransaction`, end the open transaction before a rebalance takes the partitions: commit it in the revoked handler, abort it in the lost handler, as [Confluent's example](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/examples/ExactlyOnce/Program.cs) does (not tested here).

## Checklist

- [ ]  No consumer of a transactional topic uses `read_uncommitted`, including Java consumers and Connect sinks, where it is the default.
- [ ]  Each transactional producer has a stable `TransactionalId`, unique per instance, reused across restarts.
- [ ]  `transaction.timeout.ms` is set knowing that it, plus the broker's periodic check, is how long a stuck producer normally stalls read_committed consumers.
- [ ]  Transactions contain only Kafka work, no external calls.
- [ ]  Tests of aborted messages include the control case (a read_uncommitted consumer sees them), so they cannot pass because nothing was written.

Transactions give exactly-once within Kafka; when the problem is a database write plus a message, the tool is an [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) plus [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). Related: [when a Kafka consumer commits offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
