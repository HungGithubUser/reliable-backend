# Confluent.Kafka Commit when the broker freezes: it blocked for the whole outage, and UnknownMemberId does not say whether the offset was saved

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Tested: Measured with a Kafka Testcontainers test; Tested with Confluent.Kafka 2.16 against a frozen broker
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html
- Summary: Tested with Confluent.Kafka 2.16 against a frozen broker: Commit blocked for the full 20, 60 or 90 s freeze. After freezes longer than the session timeout it either threw UnknownMemberId, with the offset sometimes saved and sometimes not (message processed twice), or returned normally and the group stalled another 45 s.

Duong Quang Hung · 17 December 2026 · Measured with [a Kafka Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaConsumerFrozenBrokerTests.cs)

Most Kafka consumers in .NET follow the same loop: consume a message, handle it, commit its offset. I wrote about [when to commit](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html) and about [a handler that is too slow](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html). This post looks at the other side: the broker stops answering while the consumer commits. What does `Commit` do? Does the consumer get the message again? Does it recover by itself?

Short answer from my test: `Commit` does not time out. It blocked for the whole freeze: 20, 60 or 90 seconds. After a freeze longer than the session timeout, it sometimes returned normally and sometimes threw `UnknownMemberId`. The exception did not tell me whether the offset was saved. In some runs it was. In others it was not, and the message was processed again.

## The setup

The test runs Confluent.Kafka 2.16.0 (native librdkafka 2.16.0, as the test logs) on .NET 10 against a real broker: the `confluentinc/cp-kafka:7.7.1` image, one broker, a topic with one partition. Each test gets its own broker.

The consumer uses `EnableAutoCommit = false` and calls `Commit(result)` after each message. Session timeout, heartbeat interval, socket timeout and max poll interval are not set, so librdkafka's defaults apply. The test produces 10 messages. When the consumer has processed offset 3, the test freezes the broker with `docker pause`, and the consumer calls `Commit` for offset 3. The TCP connections stay open and nothing answers, as in a hung VM or a network partition. Then the test unpauses the broker and watches for up to 75 seconds.

Four variants:

- **20-second freeze:** shorter than the session timeout.
- **60-second freeze:** longer than the session timeout, and equal to the default request timeout.
- **90-second freeze:** longer than both.
- **60-second freeze, two consumers:** a second consumer B in the same group. With one partition, B owns nothing until the group rebalances.

With a single broker, the group coordinator is frozen too. So the second consumer cannot take over during the freeze: there is nobody to run the rebalance. This test cannot show a takeover while the broker is down. It can only show what happens after it comes back.

[The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaConsumerFrozenBrokerTests.cs) is in reliable-orders. I ran it five times. Between runs I changed only which outcomes the assertions accept, not what the test does or measures. In runs 2 and 3 the 90-second variant failed, because I had asserted that it always throws and always processes a message twice; I then relaxed the assertions to accept both outcomes. The test asserts the outcomes and the Commit times; the stalls, error-handler calls and takeovers below are read from its output, not asserted. The 20-second variant gave the same result every time. The longer freezes did not, and the tables below show each run.

## The defaults, from the docs

From [librdkafka's CONFIGURATION.md at v2.16.0](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md):

- `session.timeout.ms`: default 45000. "If no hearts are received by the broker for a group member within the session timeout, the broker will remove the consumer from the group and trigger a rebalance."
- `heartbeat.interval.ms`: default 3000.
- `socket.timeout.ms`: default 60000. "Default timeout for network requests."
- `max.poll.interval.ms`: default 300000. Not reached here: the longest blocked call was about 90 seconds.
- `enable.auto.commit`: default `true`. The test sets it to `false`.

And from [Confluent.Kafka's source at v2.16.0](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Impl/SafeKafkaHandle.cs), this is how `Commit` waits for the result:

```
// Wait for commit to finish
IntPtr rkev = Librdkafka.queue_poll(cQueue, -1/*infinite*/);
```

There is no timeout parameter on `Commit`. The XML docs say it throws `KafkaException` "if the request failed" and `TopicPartitionOffsetException` if the result is in error.

## 20-second freeze: Commit waits, then succeeds

```
t+0.0 s   broker paused; A calls Commit for offset 3
t+20.0 s  A Commit(offset 3) returned after 20.0 s
t+20.0 s  A processed offsets 4 to 9
          processed count per offset: 0:1, 1:1, 2:1, 3:1, 4:1, 5:1, 6:1, 7:1, 8:1, 9:1
          committed offset of the group at the end: 10
```

Same result in all five runs. `Commit` blocked for exactly the length of the freeze and then returned normally. No partition was lost, no message was processed twice, and the consumer went on by itself. The consumer's thread was stuck for 20 seconds, but nothing else went wrong.

## Longer freezes: the session times out during the freeze

librdkafka's log showed the same start in every 60- and 90-second run. This is from a 90-second run:

```
t+43.8 s  SESSTMOUT: Consumer group session timed out (in join-state steady) after 45032 ms
          without a successful response from the group coordinator ...: revoking assignment and rejoining group
t+46.9 s  REQTMOUT: Timed out HeartbeatRequest in flight (after 45051ms, timeout #0):
          possibly held back by preceeding OffsetCommitRequest with timeout in 13146ms
t+56.9 s  COORD: marking the coordinator (1) dead: Local: Broker transport failure: OffsetCommitRequest failed
t+56.9 s  COMMIT: OffsetCommit for 1 partition(s) ...: manual: returned: Local: Operation in progress
t+90.0 s  COORD: marking the coordinator (1) dead: Local: Broker transport failure: OffsetCommitRequest failed
t+90.0 s  HEARTBEAT: heartbeat error response ...: Broker: Unknown member
t+90.1 s  COMMIT: OffsetCommit for 1 partition(s) ...: manual: returned: Broker: Unknown member
```

(Times count from the freeze. The session-timeout line said 45021 to 45033 ms across runs and consumers.) So the client gave up on its group membership after about 45 seconds, as the default `session.timeout.ms` says. librdkafka's INTRODUCTION.md says the same: "In the classic protocol, the client stopped fetching when session timeout expired." The commit was not given up: "Operation in progress" means librdkafka kept it and retried it until the broker came back.

The application did not hear about the lost session at that moment. Consumer A's thread was inside `Commit`, and the partitions-lost handler "may execute as a side-effect of the Consumer.Consume/Close/Dispose call (on the same thread)", as [its XML docs](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/ConsumerBuilder.cs) say. So A's lost handler ran only after `Commit` came back. In the 20- and 60-second variants the error handler was never called. In every 90-second run it was called once, at t+90.1 s, after the freeze was over: `Local_AllBrokersDown fatal=False "1/1 brokers are down"`.

### What Commit returned, and what happened next

| Run | Variant | Commit of offset 3 | First message after the unpause | Offset 3 processed |
|---|---|---|---|---|
| 1 | 60 s | returned after 60.1 s | offset 4, by A, 45.1 s after the unpause | once |
| 2 | 60 s | threw after 60.1 s | offset 3, by A, 0.1 s after the unpause | **twice** |
| 3 | 60 s | threw after 60.1 s | offset 4, by A, 0.1 s after the unpause | once |
| 4 | 60 s | returned after 60.1 s | offset 4, by A, 45.1 s after the unpause | once |
| 5 | 60 s | threw after 60.1 s | offset 3, by A, 0.1 s after the unpause | **twice** |
| 1 | 90 s | threw after 90.1 s | offset 3, by A, 0.1 s after the unpause | **twice** |
| 2 | 90 s | returned after 90.1 s | offset 4, by A, 45.1 s after the unpause | once |
| 3 | 90 s | threw after 90.1 s | offset 4, by A, 0.1 s after the unpause | once |
| 4 | 90 s | returned after 90.1 s | offset 4, by A, 45.1 s after the unpause | once |
| 5 | 90 s | threw after 90.1 s | offset 4, by A, 0.1 s after the unpause | once |
| 1 | 60 s, two consumers | threw after 60.1 s | offset 3, by B, at the unpause | **twice** |
| 2 | 60 s, two consumers | returned after 60.1 s | offset 4, by A, 45.1 s after the unpause | once |
| 3 | 60 s, two consumers | threw after 60.1 s | offset 3, by B, at the unpause | **twice** |
| 4 | 60 s, two consumers | returned after 60.1 s | offset 4, by A, 45.1 s after the unpause | once |
| 5 | 60 s, two consumers | returned after 60.1 s | offset 4, by A, 45.1 s after the unpause | once |

Every time it threw, the exception was the same: `KafkaException` with `Error.Code=UnknownMemberId`, `IsFatal=False`, "Broker: Unknown member".

Four things stand out.

- **`Commit` blocked for the whole freeze every time.** 60.1 s for a 60-second freeze, 90.1 s for a 90-second freeze. The 60-second request timeout did not end it.
- **A longer freeze did not make the result predictable.** I added the 90-second variant because 60 seconds equals `socket.timeout.ms`, and I expected a race there. But 90 seconds gave the same mix: `Commit` threw in three runs and returned normally in two.
- **`UnknownMemberId` does not tell you whether the offset was saved.** Look at the rows where `Commit` threw. When the consumer resumed at offset 4, the broker had stored the commit, even though `Commit` threw. When it resumed at offset 3, the commit had not been stored, and message 3 was processed a second time. Both happened after the same exception, at 60 and at 90 seconds.
- **When `Commit` returned normally, the group stalled for 45.1 seconds.** No message was processed twice in those runs, but nothing was processed at all until 45.1 s after the unpause.

This is the consumer-side twin of what I found for [ProduceAsync on a frozen broker](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html): an error does not mean the write did not happen.

In every run all 10 messages were processed at least once and the group's committed offset ended at 10. No message was lost. Only offset 3 was ever processed twice.

### Recovery

The consumer recovered by itself in every run, with no restart and no code to rebuild it. When `Commit` threw, processing started again 0.1 s after the unpause or sooner. When it returned normally, the first message came 45.1 s after the unpause. At that moment the broker log shows the old member being removed:

```
INFO [GroupCoordinator 1]: Member consumer-a-... in group g has failed, removing it from the group
```

45 seconds is the session timeout. Kafka's source gives a likely reason, which the test does not prove. In the broker's [GroupCoordinator](https://github.com/apache/kafka/blob/3.7/core/src/main/scala/kafka/coordinator/group/GroupCoordinator.scala) (Kafka 3.7, the version in this image), an accepted offset commit counts as a heartbeat. The commit, sent before the freeze with the old member id, was accepted after the unpause, and that renewed the old member's session for another 45 seconds. librdkafka had already dropped that member id at its own session timeout and rejoined as a new member, so the broker waited for the old one to expire ("Member ... has failed, removing it from the group") before it finished the rebalance. In the runs where Commit threw, the broker had removed the old member first, so the commit was rejected and the rebalance did not wait. So a 60-second outage stopped processing for about 105 seconds (A was assigned the partition again at t+105.1 s), and a 90-second outage for about 135 seconds (t+135.1 s).

### The second consumer during the freeze

```
t+43.9 s  B lost []
          B while the broker was frozen: 240 Consume(250 ms) calls, all returned null, longest 0.25 s
```

B kept calling `Consume`. Each call returned `null` on time; none threw. The count was 240 in all five runs. B's own session timed out at t+43.8 to t+43.9 s, like A's. It could not take the partition while the broker was frozen. In the two runs where A's `Commit` threw, B got the partition right at the unpause and started at offset 3. In the three runs where it returned normally, A got the partition back after 45.1 s and B stayed idle.

## What this means

- **`Commit` has no timeout parameter, and in my test it blocked for the whole freeze, up to 90 seconds,** past the 60-second request timeout. librdkafka has internal limits, so a much longer outage may end in an error instead; I did not test that. Your consumer thread stops with it. A health check that only looks at whether the process is alive will not see this.
- **A failed commit is not a lost commit.** After `UnknownMemberId` the offset may or may not be saved. Do not try to "undo" anything based on the exception.
- **A successful commit after a long freeze is not the end either.** In the runs where `Commit` returned normally, the group stalled for another 45 seconds.
- **Your handler can see the same message twice**, and the exception you get does not tell you whether it will. This is plain at-least-once delivery: the handler must be idempotent.
- **Your code is barely told.** The error handler stayed silent through 20- and 60-second freezes, and after 90 seconds it reported "1/1 brokers are down" only once the broker was back. The clearest signals were a `SESSTMOUT` warning in the log and the partitions-lost handler, which ran only after `Commit` returned. (`SESSTMOUT` is logged as a warning by default; the COMMIT, COORD and HEARTBEAT lines above appear only because the test sets `Debug = "cgrp"`.)
- **The duplicate can run on two consumers at once.** In the two-consumer runs where Commit threw, B processed message 3 at t+60.0 s while A was still inside `Commit`, which threw at t+60.1 s.

## What to do

- **Make the handler idempotent.** Record processed message IDs in the same transaction as the handler's writes, with a unique constraint or an insert-if-absent rather than check-then-insert, because the two copies can run at the same time. I tested that in [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).
- **Treat a `KafkaException` from `Commit` as "unknown", not "failed".** Log it and carry on with the next `Consume`, unless `e.Error.IsFatal`. Do not reprocess the message yourself, and do not crash the consumer. After `UnknownMemberId` the consumer has lost its partitions, so drop any batched work for them. In every run the consumer recovered by itself.
- **Consider keeping `Commit` off the consume thread.** With `EnableAutoCommit = true`, `EnableAutoOffsetStore = false` and `StoreOffset` after each message, librdkafka commits in the background and no call of yours blocks. I did not test that during a freeze. [The offset commit post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html) compares the options.
- **Watch for it.** Send librdkafka's log to your logger (`SetLogHandler`) and alert on `SESSTMOUT`. Track the time since the last processed message per partition, so a consumer stuck in `Commit`, or a group stalled after one, shows up.
- **Run more than one broker in production.** With one broker, the group coordinator goes down with it, and no other consumer can take over until it is back. With several, the coordinator is still one broker at a time; if it freezes, the group waits until coordination moves to another broker.

## What this test does not cover

- **One broker.** With several brokers, a frozen broker that is the group coordinator, or only the partition leader, behaves differently. The coordinator can move, and another consumer can take over during the outage. I did not test that.
- **Three freeze lengths.** 20, 60 and 90 seconds. I did not look for the point between 20 and 60 seconds where the behaviour changes, or test freezes longer than 90 seconds.
- **Five runs, one machine.** Docker in WSL2. That is enough to show that both outcomes happen, not how often each one does. I also do not know what decides between them.
- **The classic group protocol and eager rebalancing**, the defaults. I did not test `group.protocol=consumer` (KIP-848) or the cooperative-sticky assignor. librdkafka's docs say session timeouts work differently under KIP-848.
- **A freeze right before `Commit` only.** I did not freeze the broker while a fetch was in flight, while a handler was running a long time, or during `Close`.
- **Manual synchronous commit only.** Not auto-commit, `StoreOffset`, or a commit of many offsets at once.

More: [the Kafka .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html), [max.poll.interval.ms and a slow handler](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
