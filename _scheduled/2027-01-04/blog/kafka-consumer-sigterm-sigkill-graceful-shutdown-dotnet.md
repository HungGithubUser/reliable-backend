# Kafka consumer shutdown in .NET, tested: without Close() the partition stalled 44 s; a SIGKILL under auto-commit lost a message

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Tested: Measured with a Kafka Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html
- Summary: A Confluent.Kafka consumer in a .NET 10 BackgroundService, sent real SIGTERM and SIGKILL. Without Close(), the partition waited 44–47 s for the session timeout, and with StoreOffset the next consumer got the message again even after a clean exit. When SIGKILL came mid-handler, auto-commit had already committed the message (lost), while StoreOffset and Commit ran it twice.

Duong Quang Hung · 17 December 2026 · Measured with [a Kafka Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/KafkaShutdown.Tests/KafkaConsumerShutdownTests.cs)

Kubernetes stops a pod in two steps. First SIGTERM. Then, after the grace period, SIGKILL. `docker stop` does the same, with a 10-second wait by default for Linux containers (`-t N` changes it; [docker stop docs](https://docs.docker.com/reference/cli/docker/container/stop/)). In between, a .NET Kafka consumer in a `BackgroundService` has to finish its message, commit it and leave the consumer group. Does it?

In [the BackgroundService post](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html) I called `host.StopAsync()` inside the test process. That shows what the host does, but not what a real signal does to a real process, and not what SIGKILL leaves behind. So this time the consumer runs in its own process, and the test sends it the signals with `kill -TERM` and `kill -KILL`. I used .NET 10 (Microsoft.Extensions.Hosting 10.0.4), Confluent.Kafka 2.16.0 with librdkafka 2.16.0, and a cp-kafka 7.7.1 broker in Testcontainers.

## What the docs and the source say

- **SIGTERM stops the host.** On Linux, `ConsoleLifetime` registers a handler for SIGTERM (and SIGINT, SIGQUIT). It sets `context.Cancel = true`, so the runtime does not end the process, and calls `StopApplication()` ([`ConsoleLifetime.netcoreapp.cs`](https://github.com/dotnet/runtime/blob/v10.0.4/src/libraries/Microsoft.Extensions.Hosting/src/Internal/ConsoleLifetime.netcoreapp.cs)).
- **The host waits `ShutdownTimeout`, 30 seconds by default.** `HostOptions.ShutdownTimeout` is `TimeSpan.FromSeconds(30)` ([`HostOptions.cs`](https://github.com/dotnet/runtime/blob/v10.0.4/src/libraries/Microsoft.Extensions.Hosting/src/HostOptions.cs)). That default dates from .NET 7, not .NET 6: in v6.0.36 it is still 5 seconds. `BackgroundService.StopAsync` cancels the stopping token and then waits for the `ExecuteAsync` task until that timeout ([`BackgroundService.cs`](https://github.com/dotnet/runtime/blob/v10.0.4/src/libraries/Microsoft.Extensions.Hosting.Abstractions/src/BackgroundService.cs)).
- **`Dispose` is not `Close`.** Confluent.Kafka's `Dispose` "releases all resources used by this Consumer without committing offsets and without alerting the group coordinator that the consumer is exiting the group". It destroys the handle with `RD_KAFKA_DESTROY_F_NO_CONSUMER_CLOSE`. `Close` "commits offsets and unsubscribes" ([`Consumer.cs`](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Consumer.cs), [`SafeKafkaHandle.cs`](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Impl/SafeKafkaHandle.cs)). So `using var consumer` alone does not close it.
- **librdkafka defaults** ([CONFIGURATION.md](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md)): `session.timeout.ms` 45000, `heartbeat.interval.ms` 3000, `enable.auto.commit` true, `auto.commit.interval.ms` 5000, `enable.auto.offset.store` true, which stores the "offset of last message provided to application". The same page recommends `enable.auto.offset.store=false` for long-running handlers, "to make sure offsets are not auto-committed prior to processing has finished".
- **`Process.Kill()` sends SIGKILL** on Linux, not SIGTERM ([`Process.Unix.cs`](https://github.com/dotnet/runtime/blob/v10.0.4/src/libraries/System.Diagnostics.Process/src/System/Diagnostics/Process.Unix.cs)). `Process` has no method to send SIGTERM, so the test uses the shell's `kill`.

## The setup

The test starts its own dll as a child process with `dotnet exec`. The child runs a Generic Host with default `HostOptions` and one `BackgroundService`. The consumer is written the way many are:

```
protected override Task ExecuteAsync(CancellationToken stoppingToken)
{
    using var consumer = new ConsumerBuilder<string, string>(config).Build();
    consumer.Subscribe(topic);
    try
    {
        while (true)
        {
            var r = consumer.Consume(stoppingToken);
            Thread.Sleep(TimeSpan.FromSeconds(10));   // the handler; it ignores the token
            // auto: nothing | store: consumer.StoreOffset(r) | commit: consumer.Commit(r)
        }
    }
    catch (OperationCanceledException) { }
    finally
    {
        consumer.Close();                             // only in the "Close" variants
    }
    return Task.CompletedTask;
}
```

Three commit modes:

- **auto**: the defaults, `EnableAutoCommit` and `EnableAutoOffsetStore` both true;
- **store**: `EnableAutoOffsetStore = false` and `StoreOffset` after the handler, the fix from [the offset commit post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html);
- **commit**: `EnableAutoCommit = false` and a synchronous `Commit` after the handler.

The topic has one partition and three messages. Each message takes 10 seconds. The test sends SIGTERM 3 seconds into message 0, so the handler has 7 seconds left. The child prints a line for every event, and the test times the lines as they arrive. Then:

1. **Grace 40 s.** SIGTERM, and SIGKILL only if the process is still alive after 40 seconds. Then a new child starts with the same group, like a restarted pod.
2. **Grace 5 s.** SIGTERM, then SIGKILL 5 seconds later, like `terminationGracePeriodSeconds: 5`. Then a restart.
3. **Close or not.** A second consumer in the same group (in the test process, client id `b-standby`) waits with no partition. SIGTERM with a 40-second grace period. How long until it gets the partition, and where does it start? Store mode with `Close`, store mode without it, and commit mode without it.

The three scenarios run in parallel, each with its own broker. The whole test class took 1.2 minutes. I ran the final version of [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/KafkaShutdown.Tests/KafkaConsumerShutdownTests.cs) twice; the child is in [`Program.cs`](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/KafkaShutdown.Tests/Program.cs).

## The results

| Scenario | Mode | Process exit | Committed after exit | Next consumer starts at | Message 0 handled |
|---|---|---|---|---|---|
| SIGTERM, grace 40 s, `Close` | auto, store, commit | by itself, +7.0 s, code 0 | 1 | offset 1 | once |
| SIGTERM, SIGKILL after 5 s | auto | SIGKILL, +5.0 s, code 137 | **1** | offset 1 | **never finished** |
| SIGTERM, SIGKILL after 5 s | store, commit | SIGKILL, +5.0 s, code 137 | none | offset 0 | **started twice**, finished once |
| SIGTERM, grace 40 s, `Close` | store | by itself, +6.9 s, code 0 | 1 | offset 1, 1.9 to 2.0 s after exit | once |
| SIGTERM, grace 40 s, no `Close` | store | by itself, +6.9 s, code 0 | **none** | offset 0, **44.0 s** after exit | **twice** |
| SIGTERM, grace 40 s, no `Close` | commit | by itself, +6.9 s, code 0 | 1 | offset 1, **47.0 s** after exit | once |

"+" times are from SIGTERM. In the first three rows, "Message 0 handled" counts handler starts across both processes. In the last three rows the next consumer is the standby in the test process, which only receives messages; there it counts how often message 0 was delivered to a consumer.

## 1. SIGTERM: the token cancels at once, and the handler gets its 7 seconds

One run, store mode, shortened:

```
Grace40 store A: t-3.0 s start 0
Grace40 store A: t+0.0 s (test) SIGTERM
Grace40 store A: t+0.0 s stopping
Grace40 store A: t+0.0 s token-cancelled
Grace40 store A: t+7.0 s done 0
Grace40 store A: t+7.0 s stored 1
Grace40 store A: t+7.0 s consume-cancelled
Grace40 store A: t+7.0 s close-start
Grace40 store A: t+7.0 s revoked [0]
Grace40 store A: t+7.0 s offsets-committed 1
Grace40 store A: t+7.0 s close-done
Grace40 store A: t+7.0 s main-exit
Grace40 store A: t+7.0 s (test) process exited, code 0
```

The stopping token was cancelled within the same 0.1 s as the signal, in every run. The handler ignored it and finished 7 seconds later, as planned. The host waited, because 7 seconds is less than the 30-second `ShutdownTimeout`. The child printed `shutdown-timeout 30`, read from `IOptions<HostOptions>`, so the default is what I expected.

The next `Consume(stoppingToken)` threw `OperationCanceledException` right away, before returning another message: it checks the token first. The `finally` block closed the consumer, and the process exited with code 0, all within 0.1 s.

All three modes ended with committed offset 1, and the restarted child started at offset 1, 0.2 s after it was spawned. Message 0 ran once. If the handler fits inside `ShutdownTimeout` and the grace period, and `Close` runs, the commit mode does not matter.

One side note: the loop has no `await` at all, and the host still started. `ApplicationStarted` fired before the consumer got its partition, while `ExecuteAsync` was already blocked in `Consume`. That is the .NET 10 change the [BackgroundService post](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html) covers: `StartAsync` now runs all of `ExecuteAsync` with `Task.Run`. In v9.0.0 it called `ExecuteAsync` directly.

## 2. SIGKILL during the handler: auto-commit loses the message, the others repeat it

With SIGKILL 5 seconds after SIGTERM, the handler died 8 seconds into its 10. No `done`, no `finally`, no `Close`. Exit code 137, which is 128 + 9.

With the default 30 s grace period this handler would have finished, as in section 1. The 5 s grace stands in for any handler that outlives the grace period.

Then it depends on the mode.

- **auto**: the committed offset after the kill was already **1**. The offset of message 0 was stored the moment `Consume` returned it, and the 5-second auto-commit sent it while the handler was still running. The restarted consumer started at offset 1. **Message 0 never finished, and nothing will ever retry it.** No exception, no error callback: the restart simply starts at offset 1. The [offset commit post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html) showed this with a 100 ms commit interval and a simulated crash; here it is the default 5 seconds and a real SIGKILL.
- **store** and **commit**: nothing had been committed. The restart started at offset 0 and ran message 0 again, to the end. **Message 0 started twice.** Whatever the handler did in its first 8 seconds, it did again.

And the restart was slow:

```
Grace5 store: restart spawned 0.2 s after the SIGKILL, assigned [0] 42.6 s after spawn (42.8 s after the SIGKILL)
```

42.8 to 42.9 seconds after the SIGKILL, in all modes and both runs. The killed member never left the group, so the coordinator waited for it before it could hand out the partition. That fits `session.timeout.ms` 45 s counted from its last heartbeat. The arithmetic, as an inference from the timeline: the consumer got its partition at t-3.2 s and was killed at t+5.0 s. If heartbeats go every 3 s from the assignment, the last one was at t+2.8 s, 2.2 s before the kill, and 45 − 2.2 = 42.8. I did not log heartbeats or read the broker log to confirm it. In this test, nobody read the partition for those 43 seconds.

## 3. Without `Close`, a clean exit still stalls the partition for 44 to 47 seconds, and in store mode replays a message

All three variants shut down cleanly: SIGTERM, handler finished at +6.9 s, exit code 0. The only difference is the `finally` block. The 40 s grace period only makes sure no SIGKILL comes; the 7 seconds the handler needed also fit in the default 30 s grace period and the default 30 s `ShutdownTimeout`. So this is what happens at default settings. Run 1, shortened:

```
Standby store Close:    B assigned [0] 2.0 s after A exited; B's first message offset 1
Standby store no-Close: B assigned [0] 44.0 s after A exited; B's first message offset 0
Standby commit no-Close: B assigned [0] 47.0 s after A exited; B's first message offset 1
```

- **With `Close`**, the second consumer had the partition 1.9 to 2.0 seconds after the child exited. `Close` sent the leave, the group rebalanced, and the other member rejoined; I expect it learned of the rebalance from a heartbeat response (every 3 seconds by default), but I did not log that. It started at offset 1.
- **Without `Close`**, it took 44.0 seconds in store mode and 47.0 in commit mode, the same in both runs. For the broker, a disposed consumer is the same as a dead one, until the session times out. Confluent.Kafka's `Dispose` doc says as much: "If you do not call Close or Unsubscribe prior to Dispose, the group will rebalance after a timeout specified by group's `session.timeout.ms`."
- **The 3-second gap between 44.0 and 47.0 is one heartbeat interval.** The same inference as in section 2: A got its partition at t-3.1 to t-3.2 s and exited at t+6.9 s, so its last heartbeat would have been about 1.0 s before the exit, and 45 − 1.0 = 44.0. That matches store mode. Commit mode had the same timeline and took one heartbeat interval longer, in both runs. I don't know why it fell on commit mode; nothing in the mode should change the session timeout, so I do not take the mode as the cause.
- **Store mode without `Close` delivered message 0 again to the next consumer**, even though the handler finished and stored its offset. `StoreOffset` only puts the offset in memory. The auto-commit timer did not fire between `StoreOffset` and the exit (under 0.1 s apart in the log), and `Dispose` does not commit. The committed offset stayed at none, and the next consumer started at 0.
- Commit mode without `Close` had no duplicate, because `Commit` had already returned. It still waited 47.0 seconds.

So the fix from the offset commit post, `StoreOffset` after the handler, depends on `Close` on the way out. Without it, a deploy would replay the last handled message of each partition (unless an auto-commit happens to run in that short window), and leaves the partitions unread for about the session timeout.

## What to do

- **Call `consumer.Close()` in a `finally`**, not just `using`. `Dispose` neither commits nor leaves the group. In this test that was the difference between 2 seconds and 44 to 47 seconds of a stalled partition, and (store mode) between one delivery of the message and two.
- **Set `EnableAutoOffsetStore = false` and store after the handler.** With the default, a SIGKILL mid-message lost the message: its offset was committed before the handler finished. librdkafka's own docs recommend this for long handlers.
- **Make the handler finish inside both clocks.** The host waits `ShutdownTimeout` (30 s by default since .NET 7), and Kubernetes waits `terminationGracePeriodSeconds` (30 s by default, per the [pod lifecycle docs](https://kubernetes.io/docs/concepts/workloads/pods/pod-lifecycle/); a preStop hook uses part of it) before SIGKILL. The shorter one wins. A 10-second handler with a 5-second grace period started twice (store, commit) or was lost (auto). Either raise the grace period above `ShutdownTimeout` plus your preStop time, or give the handler a budget, as described in the [BackgroundService post](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html).
- **If `ShutdownTimeout` is hit, `finally` does not run in time.** The host stops waiting, `Main` returns and the process exits with the handler still on its thread. That is the 3-second variant in the BackgroundService post. Keep `ShutdownTimeout` longer than the slowest handler.
- **Make handlers idempotent anyway.** With offsets stored after the handler, a SIGKILL, an OOM kill or a node failure replays the message in flight. (With the default auto offset store it did not replay; it was lost, see section 2.) See [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).
- **Expect a pause after every hard kill.** A killed consumer holds its partitions until `session.timeout.ms`: 42.8 to 42.9 seconds here. A lower session timeout shortens that, at the cost of more false alarms on slow networks. With [cooperative-sticky](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html) only the dead member's partitions wait, but they still wait.
- **Do not use `Process.Kill()` to test graceful shutdown.** On Linux it sends SIGKILL. Send SIGTERM with `kill -TERM`, or use `docker stop`.

## What this test does not cover

- One partition, one broker, one message in flight. Confluent.Kafka 2.16.0, librdkafka 2.16.0, cp-kafka 7.7.1, .NET 10 with Microsoft.Extensions.Hosting 10.0.4. Two runs of the final test.
- A handler longer than `ShutdownTimeout` in a real process. The BackgroundService post tested that in-process.
- A handler that honours the stopping token, or a handler with its own shutdown budget.
- Static membership (`group.instance.id`), where `Close` does not leave the group, and `group.protocol=consumer` (KIP-848), where the session timeout is set on the broker. Static membership now has its own measurements: [Kafka static membership in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-static-membership-group-instance-id-dotnet.html).
- The eager assignor only (the default `range,roundrobin`). With more members and partitions, a rebalance pauses more than one partition.
- A real Kubernetes pod, a preStop hook, or `docker stop`. The test sends the same signals from the shell.
- An async handler awaited in `ExecuteAsync`. The loop here is synchronous; on .NET 10 the host waits for the task either way.
- Why the restart after SIGKILL waited 42.8 seconds. It fits the 45-second session timeout, but I did not check the broker log.

More: [Kafka consumer offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html), [a slow handler and max.poll.interval.ms](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html), [cooperative-sticky rebalancing](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html), [BackgroundService exceptions and shutdown](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html) and [the Kafka .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
