# Kafka consumer shutdown in .NET, tested: without Close() the partition stalled 44 s; a SIGKILL under auto-commit lost a message

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-26
- Tested: Measured with a Kafka Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html
- Summary: Without Close(), the partition went unread for 44 to 47 s after a clean exit. A SIGKILL mid-handler lost the message with the default offset settings.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a Kafka Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/KafkaShutdown.Tests/KafkaConsumerShutdownTests.cs)

Kubernetes stops a pod in two steps: first SIGTERM, then SIGKILL after the grace period. In between, a .NET Kafka consumer in a `BackgroundService` has to finish its message, commit it and leave the consumer group. Does it?

**Yes, if the handler finishes in time and you call `consumer.Close()`.** The next consumer then had the partition in about 2 seconds, and the message was handled once. Two things went wrong without that:

- **No `Close()`, only `using`:** a clean exit still left the partition unread for [44 to 47 seconds](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#close). With `StoreOffset`, the last message was also delivered again.
- **SIGKILL while the handler runs:** with the default offset settings [the message was lost](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#sigkill). With the offset stored after the handler, or committed there with `EnableAutoCommit = false`, it ran again.

One case is different: if a new instance joins while the last handler is running, as in a rolling deploy, `Close()` alone is not enough and [the last message runs again](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do).

So close the consumer in a `finally`, store the offset only after the handler succeeded, and keep the handler [shorter than both shutdown limits](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do): the host's `ShutdownTimeout` and the pod's grace period, each 30 seconds by default. The loop to copy is in [the offset commit post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html#the-short-answer); for a rolling deploy, add [a `Commit()` before its `Close()`](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do).

I tested this with real signals: the consumer runs in its own process on Linux, and the test sends `kill -TERM` and `kill -KILL`. Versions: .NET 10 (Microsoft.Extensions.Hosting 10.0.4), Confluent.Kafka 2.16.0 with librdkafka 2.16.0, and a cp-kafka 7.7.1 broker in Testcontainers. It did not run in a real Kubernetes pod.

## The setup: SIGTERM 3 seconds into a 10-second handler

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

This is the code under test, not a template: it has no error handling. The full loop is in [the offset commit post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html). Three commit modes:

- **auto**: the defaults, `EnableAutoCommit` and `EnableAutoOffsetStore` both true;
- **store**: `EnableAutoOffsetStore = false` and `StoreOffset` after the handler, the fix from the offset commit post;
- **commit**: `EnableAutoCommit = false` and a synchronous `Commit` after the handler.

The topic has one partition and three messages. Each message takes 10 seconds. The test sends SIGTERM 3 seconds into message 0, so the handler has 7 seconds left. Three scenarios:

1. **Grace 40 s.** SIGTERM, and SIGKILL only if the process is still alive after 40 seconds. Then a new child starts with the same group, like a restarted pod.
2. **Grace 5 s.** SIGTERM, then SIGKILL 5 seconds later, like `terminationGracePeriodSeconds: 5`. Then a restart.
3. **Close or not.** A second consumer in the same group (in the test process, client id `b-standby`) waits with no partition. SIGTERM with a 40-second grace period. How long until it gets the partition, and where does it start? Store mode with `Close`, store mode without it, and commit mode without it.

The scenarios run in parallel, each with its own broker, and the whole test class took about 1.5 minutes. The child prints a line for every event, and the test times the lines as they arrive. I ran the final version of [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/KafkaShutdown.Tests/KafkaConsumerShutdownTests.cs) six times, each on its own GitHub machine; the child is in [`Program.cs`](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/KafkaShutdown.Tests/Program.cs).

## The results

| Scenario | Mode | Process exit | Committed after exit | Next consumer starts at | Message 0 handled |
|---|---|---|---|---|---|
| SIGTERM, grace 40 s, `Close` | auto, store, commit | by itself, +6.4 to 7.0 s, code 0 | 1 | offset 1 | once |
| SIGTERM, SIGKILL after 5 s | auto | SIGKILL, +5.0 s, code 137 | **1** | offset 1 | **never finished** |
| SIGTERM, SIGKILL after 5 s | store, commit | SIGKILL, +5.0 s, code 137 | none | offset 0 | **started twice**, finished once |
| SIGTERM, grace 40 s, `Close` | store | by itself, +6.9 s, code 0 | 1 | offset 1, 1.4 to 2.0 s after exit | once |
| SIGTERM, grace 40 s, no `Close` | store | by itself, +6.9 to 7.0 s, code 0 | **none** | offset 0, **43.8 to 44.0 s** after exit | **twice** |
| SIGTERM, grace 40 s, no `Close` | commit | by itself, +6.9 to 7.0 s, code 0 | 1 | offset 1, **46.4 to 47.0 s** after exit | once |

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

The stopping token was cancelled within the same 0.1 s as the signal, in every run. The handler ignored it and finished about 7 seconds later, as planned. The host waited, because 7 seconds is less than the 30-second `ShutdownTimeout`. The child printed `shutdown-timeout 30`, read from `IOptions<HostOptions>`.

The next `Consume(stoppingToken)` threw `OperationCanceledException` right away, before returning another message: it checks the token first. The `finally` block closed the consumer, and the process exited with code 0, all within 0.1 s.

All three modes ended with committed offset 1, and the restarted child started at offset 1, 0.2 to 0.3 s after it was spawned. Message 0 ran once. If the handler finishes its message inside `ShutdownTimeout` and the grace period, `Close` runs, and [no new instance joins in the meantime](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do), the commit mode does not matter.

**It does matter if the handler stops halfway when the token is cancelled.** Let it throw then: a handler that returns early looks finished, and its offset is stored. In auto mode the offset is already stored, so `Close` commits a message that never finished. I checked this in one extra run, outside the test: auto mode committed offset 1 and lost message 0, store mode committed nothing.

## 2. SIGKILL during the handler: auto-commit loses the message, the others repeat it

With SIGKILL 5 seconds after SIGTERM, the handler died 8 seconds into its 10. No `done`, no `finally`, no `Close`. Exit code 137, which is 128 + 9. With the default 30 s grace period this handler would have finished, as in section 1. The 5 s grace stands in for any handler that outlives the grace period.

- **auto**: the committed offset after the kill was already **1**. The offset of message 0 was stored the moment `Consume` returned it, and the 5-second auto-commit sent it while the handler was still running. The restarted consumer started at offset 1. **Message 0 never finished, and nothing will ever retry it.** No exception, no error callback.
- **store** and **commit**: nothing had been committed. The restart started at offset 0 and ran message 0 again, to the end. **Message 0 started twice.** Whatever the handler did in its first 8 seconds, it did again.

### The restart waited 42 to 43 seconds for its partition

```
Grace5 store: restart spawned 0.2 s after the SIGKILL, assigned [0] 42.6 s after spawn (42.8 s after the SIGKILL)
```

It took 42.0 to 42.9 seconds after the SIGKILL, in all modes and all six runs. In that time nobody read the partition. The killed member never left the group, so the coordinator waited for it before it could hand out the partition.

That fits `session.timeout.ms` 45 s counted from its last heartbeat. In this run the consumer got its partition at t-3.1 s and was killed at t+5.0 s. If heartbeats go every 3 s from the assignment, the last one was at t+2.9 s, 2.1 s before the kill, and 45 − 2.1 = 42.9. The same sum was right to 0.1 s in 17 of the 18 restarts. It is still an inference: I did not log heartbeats or read the broker log.

## 3. Without `Close`, a clean exit still stalls the partition for 44 to 47 seconds, and in store mode replays a message

All three variants shut down cleanly: SIGTERM, handler finished at +6.9 to 7.0 s, exit code 0. The only difference is the `finally` block. The 7 seconds the handler needed also fit in the default 30 s grace period and the default 30 s `ShutdownTimeout`, so this is what happens at default settings. Run 1, shortened:

```
Standby store Close:    B assigned [0] 2.0 s after A exited; B's first message offset 1
Standby store no-Close: B assigned [0] 44.0 s after A exited; B's first message offset 0
Standby commit no-Close: B assigned [0] 46.9 s after A exited; B's first message offset 1
```

- **With `Close`**, the second consumer had the partition 1.4 to 2.0 seconds after the child exited. `Close` sent the leave, the group rebalanced, and the other member rejoined. I expect it learned of the rebalance from a heartbeat response (every 3 seconds by default), but I did not log that.
- **Without `Close`**, it took 43.8 to 44.0 seconds in store mode and 46.4 to 47.0 in commit mode, over six runs. For the broker, a disposed consumer is the same as a dead one, until the session times out.
- **Store mode without `Close` delivered message 0 again**, even though the handler finished and stored its offset. `StoreOffset` only puts the offset in memory. The auto-commit timer did not fire between `StoreOffset` and the exit (under 0.1 s apart in the log), and `Dispose` does not commit.
- **Commit mode without `Close`** had no duplicate, because `Commit` had already returned. It still waited 46.4 to 47.0 seconds.

The gap of about 3 seconds between the two modes is one heartbeat interval. By the same inference as in section 2, A got its partition at t-3.1 to t-3.2 s and exited at t+6.9 s, so its last heartbeat was about 1.0 s before the exit, and 45 − 1.0 = 44, which matches store mode. I don't know why commit mode took one interval longer; nothing in the mode should change the session timeout, so I do not take the mode as the cause.

So `StoreOffset` after the handler depends on `Close` on the way out. Without it, a deploy replays every message handled since the last auto-commit (up to 5 seconds of work by default), and leaves the partitions unread for about the session timeout.

## What to do

- **Call `consumer.Close()` in a `finally`**, not just `using var consumer`, and not on the line after the loop, as in [the example in Confluent's documentation](https://docs.confluent.io/kafka-clients/dotnet/current/overview.html). If the token is cancelled while `Consume(token)` waits for a message, it throws, and that line is skipped. `Dispose` neither commits nor leaves the group. **If you use the default offset settings, change them in the same release** (`EnableAutoOffsetStore`, below). Otherwise `Close()` also commits a message whose handler has just failed, and that message is lost.
- **With cooperative-sticky, `Close()` is not enough for an idle consumer.** If a consumer has no partitions, for example because you run more pods than partitions, its `Close()` does not tell the group that it leaves. Every rebalance in the group then waits until its session times out. This is [a librdkafka bug](https://github.com/confluentinc/librdkafka/pull/5613), fixed on 18 December 2026 but not yet in a release; 2.16.0 still has it. The default assignor does not have it. This is from librdkafka's changelog, not from my test.
- **If you use `StoreOffset`, call `Commit()` just before `Close()`.** It matters in a rolling deploy. When a new instance joined while the last handler was still running, `Close()` alone did not save the last stored offset, and the message ran again in 6 of 6 stops. With `Commit()` first it did in 0 of 6. Give it its own `try`/`catch` for `KafkaException`: it throws when there is nothing to commit, and without the `catch` your code never reaches `Close()`. **Do this only with `EnableAutoOffsetStore = false`.** With the default, `Commit()` also commits a message whose handler has just failed, even if `EnableAutoCommit` is false. In 5 of 5 runs that message was lost: the handler threw, `Commit()` saved the offset after it, and the next consumer started there. With `EnableAutoOffsetStore = false`, and `StoreOffset` only after success, it was delivered again in 5 of 5. If you call `Commit(result)` after each message, you do not need it.
- **If the broker is frozen, the stop waits until it answers again.** The extra `Commit()` does not make that longer. In a separate test I paused the only broker for 180 seconds, just before the stop. With `Commit()` and `Close()`, and with `Close()` alone, the consumer was busy for those 180 seconds, in 5 of 5 runs each. The host stopped waiting after 30. The reason: with auto-commit on, `Close()` sends the last stored offset, even if it is already committed, and waits for the reply. If that offset was not committed yet, the last message can run again.
- **Test your stop if you use `SetPartitionsRevokedHandler`.** In the same situation, `Close()` often did not return within 50 seconds, although the handler only wrote a log line. Calling `Commit()` or `Unsubscribe()` first did not prevent it. Without such a handler it never happened, so remove it if you do not need it. If you do need it and your handlers run on other threads, keep calling `Consume` until they are done, as in [the parallel consumer](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html#rolling-deploy). A `SetLogHandler` made the hang more likely: in a later series, 13 of 28 stops hung with one, 1 of 22 without. In the hung processes I looked at, `Close()` was waiting inside the Kafka client, not in my handler. All of this is with the default assignor. With cooperative-sticky, `Close()` returned in all 108 stops of a later test, where the default hung in 31 of 60. The last message did not run again either, even without `Commit()`. On Kafka 4.4, 40 stops with cooperative-sticky and 40 with `group.protocol=consumer` gave the same: no hang, no lost message, none handled twice.
- **Set `EnableAutoOffsetStore = false` and store after the handler.** With the default, a SIGKILL mid-message lost the message. Also set `AutoOffsetReset.Earliest`, as the test does. Without it, if nothing was committed on that partition yet, the next consumer skips the message: 3 of 3 runs of a separate check, with `Dispose` in place of the kill. For a group that already runs, [check its offsets first](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#first), or old messages can be handled again.
- **Make the handler finish inside both clocks.** The host waits `ShutdownTimeout` (30 s by default since .NET 7). Kubernetes waits `terminationGracePeriodSeconds` (30 s by default, per the [pod lifecycle docs](https://kubernetes.io/docs/concepts/workloads/pods/pod-lifecycle/); a preStop hook uses part of it) before SIGKILL. The shorter one wins. Either raise the grace period above `ShutdownTimeout` plus your preStop time, or give the handler a budget, as described in the [BackgroundService post](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html).
- **Keep `ShutdownTimeout` longer than the slowest handler plus `Close`.** If it is hit, `finally` does not run in time: the host stops waiting, `Main` returns and the process exits with the handler still on its thread. I tested that in a container with a 5-second `ShutdownTimeout`, 3 runs per offset mode: with the default settings the message was lost, with `StoreOffset` after the handler it ran again, and the next consumer waited about 44 seconds. **The exit code was 0**, so the exit code does not show that a handler was cut off.
- **Several consumers in one host share that timeout, and stop one after the other** by default (`ServicesStopConcurrently` is false), so their last messages add up. Set it to true, or raise the timeout.
- **Check that SIGTERM reaches .NET.** With the shell form of `ENTRYPOINT` in a Dockerfile, [your process does not receive it](https://docs.docker.com/reference/dockerfile/#shell-form-entrypoint-example). Use the exec form: `ENTRYPOINT ["dotnet", "App.dll"]`.
- **Make handlers idempotent anyway.** With offsets stored after the handler, a SIGKILL, an OOM kill or a node failure replays the message in flight. See [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).
- **Expect a pause after every hard kill.** A killed consumer holds its partitions until `session.timeout.ms`. A lower session timeout shortens that, at the cost of more false alarms on slow networks. With [cooperative-sticky](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html) only the dead member's partitions wait, but they still wait. With the default assignor, a replacement that starts at once stops the healthy consumers too: [for 43 seconds in 3 of 3 runs](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html#is-it-faster-not-in-this-test), against no pause with cooperative-sticky. With a session timeout of 10 seconds it was 8 seconds.
- **Do not use `Process.Kill()` to test graceful shutdown.** On Linux it sends SIGKILL ([`Process.Unix.cs`](https://github.com/dotnet/runtime/blob/v10.0.4/src/libraries/System.Diagnostics.Process/src/System/Diagnostics/Process.Unix.cs)), and `Process` has no method to send SIGTERM before .NET 11, which adds `Process.Signal`. Send it with `kill -TERM`, or use `docker stop`. That waits 10 seconds by default for Linux containers before SIGKILL (tested: a handler that needed 12 more seconds was killed after 10, exit code 137; `-t N` changes it; [docker stop docs](https://docs.docker.com/reference/cli/docker/container/stop/)).

## Why it works this way: the docs and the source

- **SIGTERM stops the host.** On Linux, `ConsoleLifetime` registers a handler for SIGTERM (and SIGINT, SIGQUIT). It sets `context.Cancel = true`, so the runtime does not end the process, and calls `StopApplication()` ([`ConsoleLifetime.netcoreapp.cs`](https://github.com/dotnet/runtime/blob/v10.0.4/src/libraries/Microsoft.Extensions.Hosting/src/Internal/ConsoleLifetime.netcoreapp.cs)).
- **The host waits `ShutdownTimeout`.** `HostOptions.ShutdownTimeout` is `TimeSpan.FromSeconds(30)` ([`HostOptions.cs`](https://github.com/dotnet/runtime/blob/v10.0.4/src/libraries/Microsoft.Extensions.Hosting/src/HostOptions.cs)). That default dates from .NET 7, not .NET 6: in v6.0.36 it is still 5 seconds. `BackgroundService.StopAsync` cancels the stopping token and then waits for the `ExecuteAsync` task until that timeout ([`BackgroundService.cs`](https://github.com/dotnet/runtime/blob/v10.0.4/src/libraries/Microsoft.Extensions.Hosting.Abstractions/src/BackgroundService.cs)).
- **`Dispose` is not `Close`.** Confluent.Kafka's `Dispose` "releases all resources used by this Consumer without committing offsets and without alerting the group coordinator that the consumer is exiting the group". It destroys the handle with `RD_KAFKA_DESTROY_F_NO_CONSUMER_CLOSE`. "If you do not call Close or Unsubscribe prior to Dispose, the group will rebalance after a timeout specified by group's `session.timeout.ms`." `Close` "commits offsets and unsubscribes" ([`Consumer.cs`](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Consumer.cs), [`SafeKafkaHandle.cs`](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Impl/SafeKafkaHandle.cs)).
- **librdkafka defaults** ([CONFIGURATION.md](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md)): `session.timeout.ms` 45000, `heartbeat.interval.ms` 3000, `enable.auto.commit` true, `auto.commit.interval.ms` 5000, `enable.auto.offset.store` true, which stores the "offset of last message provided to application". The same page recommends `enable.auto.offset.store=false` for long-running handlers, "to make sure offsets are not auto-committed prior to processing has finished".
- **The loop has no `await`, and the host still started.** That is a .NET 10 change: `StartAsync` now runs all of `ExecuteAsync` with `Task.Run`. In v9.0.0 it called `ExecuteAsync` directly, so there a loop like this blocks startup. `ApplicationStarted` fired here before the consumer got its partition.

## What this test does not cover

- More than one partition, broker or message in flight.
- A handler longer than `ShutdownTimeout` with several consumers in one host.
- A handler with its own shutdown budget. The [BackgroundService post](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html) tests one.
- Static membership (`group.instance.id`), where `Close` does not leave the group, and `group.protocol=consumer` (KIP-848), where the session timeout is set on the broker. A separate test of that protocol is in the list above and in [the cooperative-sticky post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html#is-it-faster-not-in-this-test).
- The eager assignor only (the default `range,roundrobin`). With more members and partitions, a rebalance pauses more than one partition.
- A real Kubernetes pod or a preStop hook. The test sends the same signals from the shell; the two cases with a stop limit that is hit used `docker stop`.
- An async handler awaited in `ExecuteAsync`. The loop here is synchronous; on .NET 10 the host waits for the task either way.

More: [Kafka consumer offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html), [a slow handler and max.poll.interval.ms](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html), [cooperative-sticky rebalancing](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html), [BackgroundService exceptions and shutdown](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html) and [the Kafka .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
