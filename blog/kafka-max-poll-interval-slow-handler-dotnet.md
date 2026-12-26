# A slow Kafka handler in .NET gets the same message processed twice: max.poll.interval.ms, tested

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Tested with Confluent.Kafka 2.16.0 on a real broker (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html
- Summary: A handler slower than max.poll.interval.ms (5 minutes by default) loses its partition, and a second instance runs the same message. How to pause safely.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Tested with Confluent.Kafka 2.16.0 on a real broker (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/MaxPollIntervalTests.cs)

The usual Kafka loop in .NET calls `Consume`, handles the message, commits, and repeats. Then one message takes longer than usual: a slow API call, a large report. What happens when it takes longer than `max.poll.interval.ms`, five minutes by default?

**A second instance gets the same message while the first is still working on it.** An email is sent twice or a card is charged twice. With the default settings, messages can also [be lost](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html#the-usual-loop-the-same-message-twice-while). The slow instance sees errors only after its handler has finished. Three tests with Confluent.Kafka 2.16 on a real broker show it:

- **The usual loop:** the message was processed twice.
- **[The fix](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html#fix):** pause everything the consumer owns and keep calling `Consume` while the handler runs. All 20 messages were handled once.
- **[A near miss](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html#near-miss):** pause only the partition of the slow message. 4 of 20 messages were skipped, with no error.

Which fix fits you?

| Your handler | Do this |
|---|---|
| You know its longest time | [Set `max.poll.interval.ms` above it](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html#raise). The cost: a handler that hangs keeps its partitions for that long |
| You cannot predict its time | [Pause everything and keep polling](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html#fix). The cost: more code, and nothing takes the partition from a handler that hangs |
| It can hang on an external call | First give that call a timeout, below the limit |

In every case, keep the handler [idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html): a rebalance for another reason can still deliver a message twice. [The tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/MaxPollIntervalTests.cs) each ran at least twice, and the numbers below repeated.

## What max.poll.interval.ms does

librdkafka, the C library inside Confluent.Kafka, [defines it](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) as the maximum allowed time between calls to consume messages. If it is exceeded, the consumer is considered failed and the group rebalances to give its partitions to another member. The default is 300,000 ms, five minutes. librdkafka checks it twice per second.

It is separate from `session.timeout.ms`. Heartbeats come from a background thread, so a consumer whose handler is busy still looks alive to the broker. Only the time between `Consume` calls catches a handler that is stuck or simply slow.

To keep the test short, I set `max.poll.interval.ms` to 6 seconds and made one handler take 12. (`session.timeout.ms`, 45 seconds by default, has to go down with it: librdkafka refuses a poll interval shorter than the session timeout.) Two consumers, X and Y, share a group and a one-partition topic, and run identical code. The group is stable (X owns the partition, Y is idle) before any message is produced.

## The usual loop: the same message, twice, while the first is still working

```csharp
// config: AutoOffsetReset = Earliest, EnableAutoCommit = false (with the default true, a crash in Handle can lose the message)
while (!stoppingToken.IsCancellationRequested)
{
    var result = consumer.Consume(stoppingToken);
    Handle(result.Message);          // the first delivery of order-1 takes 12 s
    consumer.Commit(result);
}
```

![Consumer X gets order-1 at 1.2 seconds and works on it until 13.2 seconds. Consumer Y gets the same message at 9.2 seconds.](https://hunggithubuser.github.io/reliable-backend/blog/img/kafka-max-poll-timeline.svg)

From 9.2 to 13.2 s, X is still working on a message that Y already has.

The log of the test (first run; the other runs showed the same gaps, with X and Y sometimes swapping roles in the later rebalance):

```
  1.2s X got order-1                (starts the 12 s handler)
  9.1s Y assigned [0]
  9.2s Y got order-1                (while X is still working on it)
  9.2s Y got order-2 ... order-5
 13.2s X finished the slow handler
 13.2s X commit order-1: UnknownMemberId
 13.2s X Consume: Local_MaxPollExceeded
 13.2s X lost [0]
 15.1s Y revoked [0], X assigned [0], Y assigned []
```

Eight seconds after X picked up order-1 (7.9 to 8.0 s in all runs), Y received it too: the 6-second interval, plus about two seconds of rebalance. With the default interval that would be five minutes plus the rebalance.

Y's handler is instant in the test, so Y processed and committed order-1 while X was still four seconds from finishing it. The log shows every message reached Y, so nothing was lost. But if the handler sends an email, charges a card or calls a non-idempotent API, that happened twice.

Nothing was lost because of two settings in the test:

- **`EnableAutoCommit = false`.** With the default offset settings, the client [commits order-1 in the background](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html#the-default-commits-a-message-before-your-handler) while X still works on it. Y then does not get it, and if X fails, order-1 is lost (from librdkafka's source, not tested with a slow handler). The fix below uses `EnableAutoOffsetStore = false` instead, which also prevents this.
- **`AutoOffsetReset.Earliest`.** With [the default](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html), and no offset committed on the partition yet, Y started at the end of the partition: 4 of 5 messages were never handled, in 3 of 3 runs of a separate test. The fix below needs this setting too.

Before you set `Earliest` on a group that already runs, [check its offsets](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#first), or old messages can be handled again.

### The errors come late, and they can stop your consumer

- **X's commit fails with `UnknownMemberId`**, because X is no longer a member. Only its next `Consume` reports why, with `Local_MaxPollExceeded`. Both are exceptions. The test catches them; a loop that does not, ends here.
- **Search your log for two texts**, from [librdkafka's source](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_cgrp.c#L5753): the warning `Application maximum poll interval (300000ms) exceeded by`, logged when the interval expires, and the error description `Local: Maximum application poll interval (max.poll.interval.ms) exceeded`. My test did not capture the warning.
- **X's partitions-lost callback ran at 13.2 s**, inside its next `Consume`, not when the interval expired at about 7 s. Callbacks only run on the polling thread, so they cannot be used to stop a handler that is still running. Confluent.Kafka calls the revoked handler instead when no lost handler is set, so a revoked handler that commits will see that commit fail too.
- **X's return causes a second pause.** When X called `Consume` again, it rejoined, which triggered another rebalance at 15.1 s, for the whole group with the default eager assignor. In some runs the partition went back to X, in others it stayed with Y. Each slow message would repeat this.

## The fix: keep polling while the handler runs

```csharp
// config: AutoOffsetReset = Earliest, EnableAutoCommit = true, EnableAutoOffsetStore = false
try
{
    while (!ct.IsCancellationRequested)
    {
        var result = consumer.Consume(ct);
        var handler = Task.Run(() => HandleAsync(result, ct));
        if (Task.WaitAny([handler], TimeSpan.FromSeconds(1)) < 0)   // fast messages never pause
            PollUntilDone(consumer, handler);

        // A rebalance while polling can move the partition: its new owner reads the message again.
        var owned = consumer.Assignment.Contains(result.TopicPartition);
        try
        {
            handler.GetAwaiter().GetResult();                       // rethrows a handler failure
            if (owned) consumer.StoreOffset(result);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogError(ex, "Failed at {Position}", result.TopicPartitionOffset);
            if (owned) consumer.Seek(result.TopicPartitionOffset);  // read it again, never step over it
            ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
        }
    }
}
catch (OperationCanceledException) when (ct.IsCancellationRequested) { }   // shutdown
finally { consumer.Close(); }                       // commits what was stored, then leaves the group

static void PollUntilDone(IConsumer<string, string> consumer, Task handler)
{
    var paused = new HashSet<TopicPartition>();
    while (!handler.IsCompleted)
    {
        var active = consumer.Assignment.Except(paused).ToList();   // ALL owned partitions, also newly assigned ones
        if (active.Count > 0) { consumer.Pause(active); paused.UnionWith(active); }

        var early = consumer.Consume(TimeSpan.FromMilliseconds(200));   // counts as a poll
        if (early is null) continue;
        consumer.Pause([early.TopicPartition]);                     // assigned during this very call
        paused.Add(early.TopicPartition);
        consumer.Seek(early.TopicPartitionOffset);                  // read it again after Resume
    }
    consumer.Resume(paused);
}
```

The handler runs on a worker task. If it is not finished within a second, the consumer pauses everything it owns and keeps calling `Consume`, which returns nothing for paused partitions but resets the poll interval. When the handler is done, it resumes and stores the offset, which the client commits in the background. That part is the loop from [the offset commit post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html), without its `catch` around `Consume` and `Seek`.

[The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/MaxPollIntervalTests.cs) runs a shorter version of this loop: the same pause and poll, with `Commit`, no rebalance and no failing handler. It has four partitions, so that each of the two consumers owns two, twenty messages, and the same 12-second handler on order-1:

```
  1.1s X got order-1
 13.1s X finished the slow handler
 pause whole assignment: 20 deliveries, 20 of 20 handled, no errors
```

order-1 was delivered once, every message exactly once, no rebalance in the log, and no consume or commit errors, in every run. Messages on the paused partitions simply wait.

I ran the longer loop above separately, on Kafka 3.7 with the eager and the cooperative-sticky assignor. A second consumer left the group during the 12-second handler, and two messages failed once. No message was skipped, and every handler that failed ran again.

The one-second wait before pausing comes from a measurement. When an earlier version of the test paused on every message, each of the four after the slow one took about 0.5 s to arrive. Pausing only for slow handlers removed that delay. The likely cause is the fetch that has to complete after a resume (librdkafka's `fetch.wait.max.ms` defaults to 500 ms); I measured the delay, not the cause.

## The near miss: pausing only the message's partition skips messages

The obvious version, `consumer.Pause([result.TopicPartition])`, was the first version here, and a one-partition test cannot tell the difference. With two partitions per consumer it can:

```
  2.2s X consumed order-5 while paused, dropped
  2.2s X consumed order-7 while paused, dropped
  2.2s X consumed order-14 while paused, dropped
  2.2s X consumed order-16 while paused, dropped
 pause one partition: 16 of 20 handled, 4 consumed while paused and never handled, errors: 0
```

The other partition was not paused, so the keep-alive `Consume` returned its messages, and the loop threw them away. The consumer's position had already moved past them. **Four of twenty messages skipped, with no error**, in both runs.

In the test they happened to be the only messages on that partition, so nothing after them was committed and a restart would still redeliver them. In a running system, the next message committed on that partition makes the loss permanent. Pause the whole assignment, and never drop a message that the keep-alive `Consume` returns.

## What the fix does not cover

- **A handler that fails.** The loop above reads a failed message again every five seconds, for as long as it fails. Add a retry limit and [a dead-letter store](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html), or one bad message blocks its partition and slows the others. Never store the offset of a failed message and move on: the next commit skips it.
- **A rebalance for another reason** while the handler runs, such as a deploy or a new instance, still takes the partition away. The loop then does not store the offset, and the new owner gets the message while the first handler is still running: two at the same time, and later messages of that key can overtake it. In [the usual loop with a higher limit](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html#raise), a planned rebalance waits for the handler instead. A partition newly assigned during the pause arrives unpaused, which is why the loop looks for new ones on every round. This fix only removes the rebalance the poll interval causes.
- **Shutdown.** The handler gets the stopping token and has to honour it. Otherwise shutdown waits for the whole handler and may hit the host's shutdown timeout.
- **Errors from `Consume`.** They end this loop, after `Close()`. No offset is stored for the message in progress, so it is redelivered, but something has to start the consumer again. If the error came while a handler was running, that handler is not stopped. A message that cannot be deserialized fails again after every restart.
- **Threads.** `Consume` blocks, so run the loop on its own thread (for example `Task.Factory.StartNew(..., TaskCreationOptions.LongRunning)`), not as an async method on the thread pool.

## Or raise the limit, and know the cost

The simpler fix is to set `max.poll.interval.ms` above the slowest handler you expect. That is also [the advice of librdkafka's author](https://github.com/confluentinc/confluent-kafka-dotnet/issues/785). It works, but the same setting is also how long a truly stuck handler, a deadlock or a hung HTTP call without a timeout, keeps its partitions before the group notices. With a high value, a hang stops those partitions for that long. A rebalance also waits for the slow handler, up to this limit.

Polling while you work avoids that trade-off for slow handlers: they keep the partition. But then nothing takes the partition from a hung handler any more, so put a timeout on the handler itself.

Whichever you choose, give every external call in a handler its own timeout, well below the interval.

## Checklist

- [ ]  You know your slowest handler time, and it is well below `max.poll.interval.ms`, or the consumer pauses its whole assignment and keeps polling while slow handlers run.
- [ ]  External calls in handlers have timeouts below the poll interval.
- [ ]  `UnknownMemberId` on commit (for background commits: `SetOffsetsCommittedHandler`) and `Local_MaxPollExceeded` on consume are logged and alerted on; they mean a message was probably processed twice.
- [ ]  Revoked and lost handlers do not assume they can still commit.
- [ ]  Handlers are idempotent.

## Related cases

- [When a Kafka consumer commits offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html), [cooperative-sticky rebalancing](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html), and [processing Kafka messages in parallel](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html).
- Copying a loop from this page into a `BackgroundService` on .NET 8 or 9? Start it on its own thread, [as above](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html#limits), or at least make `await Task.Yield();` the first line of `ExecuteAsync`. Otherwise `Consume` [holds up the start of the host](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html#blocking-before-the-first-await-no-longer-blocks) while the topic is empty.
- What the .NET host does to a consumer loop like this one when a handler throws or the service is stopped mid-message: [BackgroundService consumers: exceptions, startup and graceful shutdown](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html).
- A slow handler during shutdown: [what SIGTERM and SIGKILL do to the message in flight](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html).
- Measured: [a consumer stuck in Commit during a frozen broker, and the 45-second stall after it](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html).
- The RabbitMQ counterpart: [RabbitMQ consumer timeout in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html).

All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
