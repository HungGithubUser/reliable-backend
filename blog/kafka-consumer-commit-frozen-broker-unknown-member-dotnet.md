# Confluent.Kafka Commit when the broker freezes: it blocked for the whole outage, and UnknownMemberId does not say whether the offset was saved

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with a Kafka Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html
- Summary: Commit blocked for the whole freeze. After 60 or 90 s it sometimes threw UnknownMemberId, which does not say whether the offset was saved. .NET test.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a Kafka Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaConsumerFrozenBrokerTests.cs)

Most Kafka consumers in .NET follow the same loop: consume a message, handle it, commit its offset. What happens if the broker stops answering while the consumer commits? Does `Commit` time out, does the message come again, and does the consumer recover by itself?

**`Commit` did not time out. It blocked for the whole freeze: 20, 60 or 90 seconds.** What came next depended on the length of the freeze:

- **20 seconds, below the session timeout (45 s by default):** `Commit` returned normally and nothing was processed twice.
- **60 or 90 seconds:** `Commit` sometimes returned normally, and then the group stalled for another 45 seconds. Sometimes it threw `UnknownMemberId`. That exception does not say whether the offset was saved: in some runs it was, in others the message was processed again.

No message was lost, and the consumer recovered by itself in every run. So [make the handler idempotent](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html#do), treat a failed `Commit` as "unknown", and go on consuming.

**Was your broker fine?** Then check for a slow handler first. If the time between two `Consume` calls passes `max.poll.interval.ms` (5 minutes by default), `Commit` throws the same `UnknownMemberId`, and the next `Consume` throws `Local_MaxPollExceeded`. See [max.poll.interval.ms and a slow handler](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html).

I tested this with Confluent.Kafka 2.16.0, manual commit and one broker, in five runs. If you commit in the background, your loop should not block like this ([a smaller check of that](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html#background) is at the end), but [`Close()` still can](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do).

## The setup: the broker freezes right before a Commit

[The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaConsumerFrozenBrokerTests.cs) runs Confluent.Kafka 2.16.0 (native librdkafka 2.16.0, as the test logs) on .NET 10 against a real broker: the `confluentinc/cp-kafka:7.7.1` image, one broker, a topic with one partition. Each test gets its own broker.

The consumer uses `EnableAutoCommit = false` and calls `Commit(result)` after each message. Session timeout, heartbeat interval, socket timeout and max poll interval are not set, so librdkafka's defaults apply.

The test produces 10 messages. When the consumer has processed offset 3, the test freezes the broker with `docker pause`, and the consumer calls `Commit` for offset 3. The TCP connections stay open and nothing answers, as in a hung VM or a network partition. Then the test unpauses the broker and watches for up to 75 seconds.

Four variants:

- **20-second freeze:** shorter than the session timeout.
- **60-second freeze:** longer than the session timeout, and equal to the default request timeout.
- **90-second freeze:** longer than both.
- **60-second freeze, two consumers:** a second consumer B in the same group. With one partition, B owns nothing until the group rebalances.

With a single broker, the group coordinator (the broker that manages the group) is frozen too. So this test cannot show a takeover while the broker is down, only what happens after it comes back.

I ran the test five times. Between runs I changed only which outcomes the assertions accept, not what the test does or measures. In runs 2 and 3 the 90-second variant failed, because I had asserted that it always throws and always processes a message twice. The test asserts the outcomes and the `Commit` times. The stalls, error-handler calls and takeovers below are read from its output, not asserted.

## The defaults, from the docs

From [librdkafka's CONFIGURATION.md at v2.16.0](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md):

- `session.timeout.ms`: default 45000. "If no hearts are received by the broker for a group member within the session timeout, the broker will remove the consumer from the group and trigger a rebalance."
- `heartbeat.interval.ms`: default 3000.
- `socket.timeout.ms`: default 60000. "Default timeout for network requests."
- `max.poll.interval.ms`: default 300000. Not reached here: the longest blocked call was about 90 seconds.
- `enable.auto.commit`: default `true`. The test sets it to `false`.

`Commit` has no timeout parameter. This is how it waits for the result, from [Confluent.Kafka's source at v2.16.0](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Impl/SafeKafkaHandle.cs):

```
// Wait for commit to finish
IntPtr rkev = Librdkafka.queue_poll(cQueue, -1/*infinite*/);
```

The XML docs say it throws `KafkaException` "if the request failed" and `TopicPartitionOffsetException` if the result is in error.

## 20-second freeze: Commit waits, then succeeds

```
t+0.0 s   broker paused; A calls Commit for offset 3
t+20.0 s  A Commit(offset 3) returned after 20.0 s
t+20.0 s  A processed offsets 4 to 9
          processed count per offset: 0:1, 1:1, 2:1, 3:1, 4:1, 5:1, 6:1, 7:1, 8:1, 9:1
          committed offset of the group at the end: 10
```

Same result in all five runs. `Commit` blocked for exactly the length of the freeze and then returned normally. No partition was lost and no message was processed twice. The consumer's thread was stuck for 20 seconds, but nothing else went wrong.

## Longer freezes: the session times out during the freeze

librdkafka's log showed the same start in every 60- and 90-second run. This is from a 90-second run (times count from the freeze):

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

- **The client gave up its group membership after about 45 seconds**, as the default `session.timeout.ms` says. The log line said 45021 to 45033 ms across runs and consumers. librdkafka's INTRODUCTION.md says the same: "In the classic protocol, the client stopped fetching when session timeout expired."
- **It did not give up the commit.** "Operation in progress" means librdkafka kept it and retried it until the broker came back.

The application did not hear about the lost session at that moment. The partitions-lost handler "may execute as a side-effect of the Consumer.Consume/Close/Dispose call (on the same thread)", as [its XML docs](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/ConsumerBuilder.cs) say. That thread was inside `Commit`, so consumer A's handler ran only after `Commit` came back.

In the 20- and 60-second variants the error handler was never called. In every 90-second run it was called once, at t+90.1 s, after the freeze was over: `Local_AllBrokersDown fatal=False "1/1 brokers are down"`.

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

Four things stand out:

- **`Commit` blocked for the whole freeze every time.** 60.1 s for a 60-second freeze, 90.1 s for a 90-second freeze. The 60-second request timeout did not end it.
- **`UnknownMemberId` does not tell you whether the offset was saved.** Look at the rows where `Commit` threw. When the consumer resumed at offset 4, the broker had stored the commit. When it resumed at offset 3, it had not, and message 3 was processed a second time. Both happened after the same exception, at 60 and at 90 seconds.
- **When `Commit` returned normally, the group stalled for 45.1 seconds.** No message was processed twice in those runs, but nothing was processed at all until 45.1 s after the unpause.
- **A longer freeze did not make the result predictable.** I expected a race at 60 seconds, because that equals `socket.timeout.ms`. But 90 seconds gave the same mix: `Commit` threw in three runs and returned normally in two.

In every run all 10 messages were processed at least once and the group's committed offset ended at 10. Only offset 3 was ever processed twice. A producer has the same problem, see [ProduceAsync on a frozen broker](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html): an error does not mean the write did not happen.

### Why a normal return was followed by a 45-second stall

At the moment the first message came, 45.1 s after the unpause, the broker log shows the old member being removed:

```
INFO [GroupCoordinator 1]: Member consumer-a-... in group g has failed, removing it from the group
```

45 seconds is the session timeout. Kafka's source gives a likely reason, which the test does not prove. In the broker's [GroupCoordinator](https://github.com/apache/kafka/blob/3.7/core/src/main/scala/kafka/coordinator/group/GroupCoordinator.scala) (Kafka 3.7, the version in this image), an accepted offset commit counts as a heartbeat:

- **Commit accepted:** it was sent while A still had the old member id, and it renewed the old member's session for another 45 seconds. librdkafka had already dropped that id and rejoined as a new member, so the broker waited for the old one to expire before it finished the rebalance.
- **Commit threw:** no stall. The likely reason is that the broker had removed the old member first, so the rebalance did not wait. That does not explain the runs in the table that threw and still saved the offset.

So when `Commit` returned, a 60-second outage stopped processing for about 105 seconds (A was assigned the partition again at t+105.1 s), and a 90-second outage for about 135 seconds (t+135.1 s).

### A second consumer did not help during the freeze

```
t+43.9 s  B lost []
          B while the broker was frozen: 240 Consume(250 ms) calls, all returned null, longest 0.25 s
```

B kept calling `Consume`. Each call returned `null` on time; none threw. The count was 240 in all five runs. B's own session timed out at t+43.8 to t+43.9 s, like A's.

In the two runs where A's `Commit` threw, B got the partition right at the unpause and started at offset 3. In the three runs where it returned normally, A got the partition back after 45.1 s and B stayed idle.

**The duplicate can run on two consumers at once.** In the runs where `Commit` threw, B processed message 3 at t+60.0 s while A was still inside `Commit`, which threw at t+60.1 s.

## What to do

- **Make the handler idempotent.** Record processed message IDs in the same transaction as the handler's writes. Use a unique constraint or an insert-if-absent rather than check-then-insert, because the two copies can run at the same time. I tested that in [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

- **Treat a `KafkaException` from `Commit` as "unknown", not "failed".** Log it and carry on with the next `Consume`, unless `e.Error.IsFatal`. Do not reprocess the message yourself, do not undo its work, and do not crash the consumer. After `UnknownMemberId` the consumer has lost its partitions, so drop any batched work for them. Adapted from the test, which also catches fatal errors:

  ```csharp
  // config: EnableAutoCommit = false (with the default true, a crash in the handler can lose the message)
  try
  {
      consumer.Commit(result);
  }
  catch (KafkaException e) when (!e.Error.IsFatal)
  {
      // unknown: the offset may or may not be saved
      Console.WriteLine($"Commit of {result.TopicPartitionOffset}: {e.Error.Code}");
  }
  ```

  During a rebalance, `Commit` can also throw a `KafkaException` with `Local_State`. [Confluent's docs](https://docs.confluent.io/kafka-clients/dotnet/current/overview.html) say you can ignore it with at-least-once processing (from the docs, not tested).

- **Watch for it, because your code is barely told.** The clearest signals were a `SESSTMOUT` warning in librdkafka's log and the partitions-lost handler, which ran late. Send librdkafka's log to your logger (`SetLogHandler`) and alert on `SESSTMOUT`. If you also set a revoked handler, test your stop: with both, [`Close()` hung](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do) in 13 of 28 stops where a new instance joined during the last handler. `SESSTMOUT` is logged by default; the COMMIT, COORD and HEARTBEAT lines above appear only because the test sets `Debug = "cgrp"`. Also track the time since the last processed message per partition: a health check that only looks at whether the process is alive will not see a thread stuck in `Commit`.

- **Run more than one broker in production.** With one broker, the group coordinator goes down with it, and no other consumer can take over until it is back. With several, the coordinator is still one broker at a time; if it freezes, the group waits until coordination moves to another broker.

### Consider committing in the background

With `EnableAutoCommit = true`, `EnableAutoOffsetStore = false` and `StoreOffset` after each message, librdkafka commits in the background. [The offset commit post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html) has the full loop and compares the options.

I ran that loop through the 60-second freeze three times, as a separate check that is not in the repository:

- **Nothing blocked.** No call took longer than 0.4 s, and the partitions-lost handler ran during the freeze, at the session timeout.
- **The cost is a larger replay.** In two runs the background commit was rejected with `UnknownMemberId`, and all 10 messages were processed again, because none had been committed before the freeze. They come again only with `AutoOffsetReset.Earliest`: by default, a partition without a committed offset [starts at its end](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html), and they are skipped. In the third it was accepted, and the group stalled for 45 seconds.

## What this test does not cover

- **Several brokers.** Then the frozen one can be the group coordinator, or only the partition leader. The coordinator can move, and another consumer can take over during the outage.
- **Other freeze lengths.** I did not look for the point between 20 and 60 seconds where the behaviour changes, or test freezes longer than 90 seconds. librdkafka has internal limits, so a much longer outage may end in an error instead.
- **How often each outcome happens.** Five runs on one machine (Docker in WSL2) show that both happen, not how often. I also do not know for sure what decides between them.
- **Other group settings.** These are the defaults: the classic group protocol and eager rebalancing. I did not test `group.protocol=consumer` (KIP-848), where librdkafka's docs say session timeouts work differently, or the cooperative-sticky assignor.
- **A freeze at another moment:** while a fetch was in flight, while a handler was running a long time, or during `Close`.
- **A commit of many offsets at once.**

More: [the Kafka .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html), [max.poll.interval.ms and a slow handler](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
