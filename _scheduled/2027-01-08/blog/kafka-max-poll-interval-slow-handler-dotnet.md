# A slow Kafka handler in .NET gets the same message processed twice: max.poll.interval.ms, tested

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Tested: Tested with Confluent.Kafka 2.16.0 on a real broker (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html
- Summary: Tested with Confluent.Kafka 2.16 on a real broker: with max.poll.interval.ms at 6 s, a 12 s handler lost its partition, a second instance processed the same message while the first was still working, and the first commit failed with UnknownMemberId. Pausing the whole assignment and polling fixed it; pausing only the message's partition silently skipped 4 of 20 messages.

Duong Quang Hung · 17 December 2026 · Tested with Confluent.Kafka 2.16.0 on a real broker (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/MaxPollIntervalTests.cs)

The usual Kafka consumer loop in .NET calls `Consume`, handles the message, commits, and repeats. Most of the time that is fine. Then one message takes longer than usual, a slow API call or a large report, and the same message is processed twice, by a second instance while the first is still working on it. The only signs in the test were errors from the slow instance once its handler finished (librdkafka also logs a max-poll warning, which I did not capture). The setting behind it is `max.poll.interval.ms`. I tested it with Confluent.Kafka 2.16 on a real broker, in [three tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/MaxPollIntervalTests.cs): the naive loop, a fix that keeps the partition, and a near miss of that fix that skips messages. Each ran at least twice; the numbers below repeated.

## What max.poll.interval.ms does

librdkafka, which Confluent.Kafka wraps, [defines it](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) as the maximum allowed time between calls to consume messages; if it is exceeded, the consumer is considered failed and the group rebalances to give its partitions to another member. The default is 300,000 ms, five minutes. It is separate from `session.timeout.ms`: heartbeats come from a background thread, so a consumer whose handler is busy still looks alive to the broker. Only the time between `Consume` calls catches a handler that is stuck or simply slow. librdkafka checks it twice per second.

To keep the test short, I set `max.poll.interval.ms` to 6 seconds and made one handler take 12. Two consumers, X and Y, share a group and a one-partition topic, and run identical code. The group is stable (X owns the partition, Y is idle) before any message is produced.

## The naive loop: the same message, twice, while the first is still working

```csharp
while (!stoppingToken.IsCancellationRequested)
{
    var result = consumer.Consume(stoppingToken);
    Handle(result.Message);          // the first delivery of order-1 takes 12 s
    consumer.Commit(result);
}
```

The timeline from the test (first run; the other runs showed the same gaps, with X and Y sometimes swapping roles in the later rebalance):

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

Eight seconds after X picked up order-1 (7.9 to 8.0 s in all runs), Y received it too: the 6-second interval, plus about two seconds of rebalance. With the default interval that would be five minutes plus the rebalance. Y's handler is instant in the test, so Y processed and committed order-1 while X was still four seconds from finishing it. X's commit afterwards fails with `UnknownMemberId`, because X is no longer a member, and only its next `Consume` reports why, with `Local_MaxPollExceeded`. The log shows every message reached Y, so nothing was lost. But if the handler sends an email, charges a card or calls a non-idempotent API, that happened twice.

Two more things in that timeline. X's partitions-lost callback ran at 13.2 s, inside its next `Consume`, not when the interval expired at about 7 s: callbacks only run on the polling thread, so they cannot be used to stop a handler that is still running. (Confluent.Kafka calls the revoked handler instead when no lost handler is set, so a revoked handler that commits will see that commit fail too.) And when X called `Consume` again, it rejoined, which triggered another rebalance at 15.1 s, a second pause for the whole group with the default eager assignor; in some runs the partition went back to X, in others it stayed with Y. Each slow message would repeat this.

## The fix: keep polling while the handler runs

```csharp
var result = consumer.Consume(stoppingToken);
var handler = Task.Run(() => Handle(result.Message));

if (!handler.Wait(TimeSpan.FromSeconds(1)))        // fast messages never pause
{
    var paused = consumer.Assignment;              // ALL owned partitions, not just this message's
    consumer.Pause(paused);
    while (!handler.IsCompleted)
    {
        var unexpected = consumer.Consume(TimeSpan.FromMilliseconds(200)); // counts as a poll
        if (unexpected is not null) throw new InvalidOperationException("consumed while paused");
    }
    consumer.Resume(paused);
}
handler.GetAwaiter().GetResult();                  // rethrows a handler failure: never commit it
consumer.Commit(result);
```

The handler runs on a worker task. If it is not finished within a second, the consumer pauses everything it owns and keeps calling `Consume`, which returns nothing for paused partitions but resets the poll interval. When the handler is done, it resumes and commits. This is the loop [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/MaxPollIntervalTests.cs) runs (the test records unexpected messages instead of throwing, and has no failing handler), with four partitions so that each of the two consumers owns two, twenty messages, and the same 12-second handler on order-1:

```
  1.1s X got order-1
 13.1s X finished the slow handler
 pause whole assignment: 20 deliveries, 20 of 20 handled, no errors
```

order-1 was delivered once, every message exactly once, no rebalance in the log, and no consume or commit errors, in every run. Messages on the paused partitions simply wait.

## The near miss: pausing only the message's partition skips messages

The obvious version, `consumer.Pause([result.TopicPartition])`, is what I wrote first, and a one-partition test cannot tell the difference. With two partitions per consumer it can:

```
  2.2s X consumed order-5 while paused, dropped
  2.2s X consumed order-7 while paused, dropped
  2.2s X consumed order-14 while paused, dropped
  2.2s X consumed order-16 while paused, dropped
 pause one partition: 16 of 20 handled, 4 consumed while paused and never handled, errors: 0
```

The other partition was not paused, so the keep-alive `Consume` returned its messages, and the loop threw them away. The consumer's position had already moved past them. **Four of twenty messages skipped, with no error**, in both runs. In the test they happened to be the only messages on that partition, so nothing after them was committed and a restart would still redeliver them; in a running system, the next message committed on that partition makes the loss permanent. Pause the whole assignment, and treat anything the keep-alive `Consume` returns as a bug.

## What the fix does not cover

- **A handler that fails.** The test handler never throws. In real code, check the task before committing: `handler.Wait` rethrows a failure from the first second as an `AggregateException`, and a later failure leaves the task faulted. Do not commit a failed message and move on, because the next commit on that partition skips it; retry it, dead-letter it, or stop.
- **A rebalance for another reason** while the handler runs, such as a deploy or a new instance, still takes the partition away; the final commit then fails and the message is redelivered. A partition newly assigned during the pause also arrives unpaused, so pause it in the partitions-assigned handler too, or the check above fires. This fix only removes the rebalance the poll interval causes.
- **Shutdown.** The keep-alive loop should also watch the stopping token, or shutdown waits for the whole handler and may hit the host's shutdown timeout anyway.
- **Threads.** `Consume` blocks, so run the loop on its own thread (for example `Task.Factory.StartNew(..., TaskCreationOptions.LongRunning)`), not as an async method on the thread pool.

The one-second wait before pausing comes from a measurement: an earlier version of the test paused and resumed on every message, and after the slow message each of the remaining four took about 0.5 s to arrive. The likely cause is the fetch that has to complete after a resume (librdkafka's `fetch.wait.max.ms` defaults to 500 ms); I measured the delay, not the cause. Pausing only for slow handlers removed it. A later test adds a piece: `Pause` discards the messages the client has already fetched for the partition, and `Resume` fetches them again ([measured in the post on consumer memory](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html)).

## Or raise the limit, and know the cost

The simpler fix is to set `max.poll.interval.ms` above the slowest handler you expect. That works, but the same setting is also how long a truly stuck handler, a deadlock or a hung HTTP call without a timeout, keeps its partition before the group notices. With a high value, a hang stops that partition for that long. Polling while you work avoids that trade-off for slow handlers: they keep the partition, and you can still put a timeout on the handler itself.

Whichever you choose, give every external call in a handler its own timeout, well below the interval, and keep handlers [idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), because a rebalance for any other reason (a deploy, a crashed instance) also redelivers whatever was not committed yet.

## Checklist

- [ ]  You know your slowest handler time, and it is well below `max.poll.interval.ms`, or the consumer pauses its whole assignment and keeps polling while slow handlers run.
- [ ]  External calls in handlers have timeouts below the poll interval.
- [ ]  `UnknownMemberId` on commit and `Local_MaxPollExceeded` on consume are logged and alerted on; they mean a message was probably processed twice.
- [ ]  Revoked and lost handlers do not assume they can still commit.
- [ ]  Handlers are idempotent.

Related: [when a Kafka consumer commits offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html), [cooperative-sticky rebalancing](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html), and [processing Kafka messages in parallel](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

The RabbitMQ counterpart: [RabbitMQ consumer timeout in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html).

What the .NET host does to a consumer loop like this one when a handler throws or the service is stopped mid-message: [BackgroundService consumers: exceptions, startup and graceful shutdown](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html).

Related, measured: [a consumer stuck in Commit during a frozen broker, and the 45-second stall after it](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html).

Blocking retries run into the same limit: [a message retried in place for longer than max.poll.interval.ms was handled twice](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html).

A slow handler during shutdown: [what SIGTERM and SIGKILL do to the message in flight](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
