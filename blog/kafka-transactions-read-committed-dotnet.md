# Kafka transactions in .NET: an unfinished transaction stalls read_committed consumers of its partition, tested

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Tested: Tested with Confluent.Kafka 2.16.0 on Confluent Platform 7.7.1 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html
- Summary: Tested with Confluent.Kafka 2.16 on a real broker: aborted messages are hidden by the default read_committed but returned by read_uncommitted, and one hung transaction held back all later messages on its partition, even non-transactional ones, until the broker timed it out (13 to 15 s with a 10 s transaction timeout).

Duong Quang Hung · 17 December 2026 · Tested with Confluent.Kafka 2.16.0 on Confluent Platform 7.7.1 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaTransactionTests.cs)

Kafka transactions let a producer write several messages atomically: consumers see all of them or none. In .NET, with Confluent.Kafka, that is `TransactionalId`, `InitTransactions`, `BeginTransaction` and `CommitTransaction`. What gets less attention is the consumer side, where two things can surprise you: what an aborted transaction looks like to consumers, and what an unfinished one does to everyone reading the same partition. I tested both with Confluent.Kafka 2.16 on a real broker (Confluent Platform 7.7), in [two tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaTransactionTests.cs): the hung-transaction test ran three times, the abort test twice after a fix described below.

## Aborted messages: hidden with read_committed, visible with read_uncommitted

A transactional producer writes five messages and aborts, then writes three and commits. Two consumers read the partition from the beginning:

```
read_committed:   committed-1, committed-2, committed-3
read_uncommitted: all 8, including aborted-1 ... aborted-5
```

librdkafka's `isolation.level` [defaults to `read_committed`](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md), so a Confluent.Kafka consumer hides aborted messages unless someone changed it (the tests set the level explicitly; the default is from the documentation). A consumer set to `read_uncommitted` returns all messages, even those from aborted transactions, and will act on events that were rolled back. The catch is that the Java consumer's default is `read_uncommitted`, so Java services, Kafka Connect sinks and `kafka-console-consumer` read aborted data unless configured otherwise. If you use transactions, check every consumer of those topics, not only the .NET ones.

A side finding from the first run: without a `Flush` before `AbortTransaction`, the read_uncommitted consumer saw only the three committed messages, so the five had never reached the broker: `Produce` returns before anything is sent, and the abort came first and dropped them (librdkafka purges outstanding messages on abort; the test did not inspect the delivery reports). It means a test that checks "aborted messages are hidden" can pass for the wrong reason. What caught it was the control case, the read_uncommitted consumer that should see them. The test now flushes before aborting, so the five are on the broker and hidden by the consumer, not by the producer.

## An unfinished transaction holds back the whole partition

The more dangerous case. A transactional producer begins a transaction, writes one message, and then hangs: no commit, no abort, as a process stuck in a deadlock or a long GC pause would. Afterwards an ordinary, non-transactional producer writes five messages to the same partition. The transaction timeout is set to 10 seconds to keep the test short (librdkafka's default `transaction.timeout.ms` is 60 seconds).

```
  1.6s transactional producer wrote 1 message and hangs
  1.7s plain producer wrote 5 messages
  2.3s read_uncommitted got in-open-transaction, plain-1 ... plain-5
 15.8s read_committed got plain-1 ... plain-5
```

The read_uncommitted consumer got everything at once. The read_committed consumer got **nothing until the transaction timed out**, about 14 seconds after the hung write in this run, including the five messages that had nothing to do with any transaction. The explanation is that the broker gave up on the hung transaction and aborted it (the test does not observe the abort itself); the transactional message was not delivered within the test window. Across three runs, the plain messages reached the read_committed consumer 15.0, 15.8 and 16.1 seconds into the test, with the hung write at about 1.6 seconds.

The reason is how read_committed works: the broker serves read_committed consumers only up to the last stable offset, the first offset of the oldest transaction on the partition that is still open, and the consumer delivers in offset order, so it cannot skip past the open transaction's undecided message. One open transaction therefore blocks every message behind it on that partition, from every producer. The few seconds beyond the 10-second timeout fit the broker's periodic check for timed-out transactions (`transaction.abort.timed.out.transaction.cleanup.interval.ms`, 10 seconds by default); I measured the delay, not the cause. With the default 60-second timeout, expect a stall of a minute or more.

In practice this shows up as consumers whose committed offsets on some partitions stop moving while the producers of those partitions look healthy, which is hard to diagnose if you do not know one of them is transactional.

## What helps

- **A stable `TransactionalId` per producer instance**, the same across restarts. librdkafka's reference says it lets a restarted producer make sure transactions from earlier instances have been finalized, and fences off zombie instances. So a crashed producer that restarts quickly clears its open transaction on `InitTransactions` instead of leaving it to the timeout (documented, not tested here). A random id per start, as in this test, does not, and it does not help with a producer that is alive but hung, as tested: only the timeout ends that. In autoscaled deployments a stable per-instance id needs something like StatefulSet ordinals.
- **Keep transactions short**, and never wait on external calls inside one; it lowers the odds of a hang, though only the timeout bounds one.
- **Choose `transaction.timeout.ms` deliberately**: it is how long one stuck producer can stop every read_committed consumer of the partitions it wrote to.
- **Alert on committed offsets that stop moving**, or on a growing gap between a partition's high watermark and its last stable offset.

## Checklist

- [ ]  No consumer of a transactional topic uses `read_uncommitted`, including Java consumers and Connect sinks, where it is the default.
- [ ]  Each transactional producer has a stable `TransactionalId`, unique per instance, reused across restarts.
- [ ]  `transaction.timeout.ms` is set knowing it bounds how long a stuck producer stalls read_committed consumers.
- [ ]  Transactions contain only Kafka work, no external calls.
- [ ]  Tests of aborted messages include the control case (a read_uncommitted consumer sees them), so they cannot pass because nothing was written.

Transactions give exactly-once within Kafka; when the problem is a database write plus a message, the tool is an [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) plus [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). Related: [when a Kafka consumer commits offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
