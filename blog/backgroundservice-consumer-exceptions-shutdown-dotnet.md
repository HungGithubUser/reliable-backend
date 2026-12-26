# BackgroundService message consumers in .NET 10: exceptions, startup and graceful shutdown, tested

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Tested on .NET 10.0.16; shutdown with Confluent.Kafka 2.16 on a real broker (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html
- Summary: On .NET 10, an unhandled exception in a BackgroundService stops the host with exit code 0. How to return 1, and why return 0 in Program.cs breaks that.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Tested on .NET 10.0.16; shutdown with Confluent.Kafka 2.16 on a real broker (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/BackgroundServiceTests.cs)

**By default, an unhandled exception in a `BackgroundService` stops the whole host, and on .NET 10 the process still exits with code 0.** [How to make it exit with 1](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html#stophost).

Your message consumer is a `BackgroundService`: a loop in `ExecuteAsync` that reads a message, handles it and commits it. What does the host do when the loop throws, when it blocks at startup, and when it is told to stop halfway through a message?

On .NET 10, with the default settings:

- **The loop throws:** the whole host stops, healthy services included, and the process still exits with code 0. Set `Environment.ExitCode = 1` yourself, and do not end `Program.cs` with `return 0;`. In a Windows Service that is not enough: see the section on exceptions.
- **The loop blocks before its first `await`:** startup is no longer held up. On .NET 8 and 9 it is.
- **The host stops while a message is being handled:** it waits up to `ShutdownTimeout`, 30 seconds by default. If the handler needs longer (tested with a 3-second timeout), the message is left uncommitted and the consumer is still in its group. That is with `EnableAutoCommit = false`: with Kafka's default settings [the message can be lost](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html). Make the timeout longer than your slowest handler.

All three were tested in [one test class](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/BackgroundServiceTests.cs): exceptions and startup with plain hosted services, shutdown with a Confluent.Kafka consumer on a real broker. Every result was the same in each run, as expected: most of the timings come from fixed delays in the test.

```
ShutdownTimeout default: 30 s
BackgroundServiceExceptionBehavior default: StopHost
```

## An unhandled exception stops the whole host, with exit code 0

The test host runs two services. A heartbeat ticks every 100 ms, and a second service throws one second after starting. The host is started with `RunAsync`, as a normal `Program.cs` would. The test captures the logged errors and reads `Environment.ExitCode` after the run.

```
StopHost (default): host began stopping at 1.0 s and the run ended
                    heartbeat: 10-11 ticks (the first second), then none
                    logged: Error BackgroundServiceFaulted, Critical BackgroundServiceStoppingHost
                    Environment.ExitCode: 0
Ignore:             host kept running; the failed service's task is Faulted
                    heartbeat kept ticking (15-16 at 1.5 s, 30 at 3 s)
                    logged: Error BackgroundServiceFaulted, once
                    Environment.ExitCode: 0
```

### StopHost, the default: exit code 0 hides the failure

One consumer's bug stops the whole host. The healthy heartbeat stops too: not because it failed, but because the host cancels every service's token when it shuts down. That is usually what you want, with one catch: **the exit code is still 0**.

- A Kubernetes Deployment restarts the container anyway, because its restart policy is `Always`.
- A Kubernetes Job, `restartPolicy: OnFailure`, or systemd's `Restart=on-failure` sees a clean exit and does not restart it.
- A dashboard shows "Completed", not "Error".

If anything depends on the exit code and you are on .NET 10 or earlier, put a `catch` around everything in `ExecuteAsync` (building the consumer and `Subscribe` can fail too). Skip it when `stoppingToken` is cancelled, or a normal stop looks like a failure.

```csharp
catch (Exception) when (!stoppingToken.IsCancellationRequested)
{
    Environment.ExitCode = 1;   // .NET 10 and earlier: the host would exit with 0
    throw;
}
```

**This only works if your `Program.cs` returns nothing.** If it ends in `return 0;`, .NET [ignores `Environment.ExitCode`](https://learn.microsoft.com/en-us/dotnet/api/system.environment.exitcode), and the process exits with 0. Write `return Environment.ExitCode;` there instead: then it exits with 1. I tested both on .NET 10.0.16.

**In a Windows Service this is not enough.** The host tells Windows that the service stopped normally, [with its own exit code](https://github.com/dotnet/runtime/blob/v10.0.16/src/libraries/System.ServiceProcess.ServiceController/src/System/ServiceProcess/ServiceBase.cs#L503-L535), not `Environment.ExitCode`. Microsoft's [Windows Service guide](https://learn.microsoft.com/en-us/dotnet/core/extensions/windows-service) calls `Environment.Exit(1)` in the catch instead, so that the configured recovery options restart it. That skips the graceful stop of your other services (from the docs and the 10.0.16 source, not tested).

From .NET 11, `RunAsync` fails with the service's exception and the process typically exits non-zero ([.NET 11 breaking change note](https://learn.microsoft.com/en-us/dotnet/core/compatibility/extensions/11/ihost-runasync-stopasync-throw-backgroundservice-failure)). I did not rerun this test on .NET 11.

### Ignore: the consumer is gone and the process looks healthy

With `Ignore` the exception is logged once, and that is all. Nothing restarts the consumer, the process keeps running, and its health checks will presumably stay green unless one of them looks at the consumer. After the one log line, the only sign is a growing consumer lag.

Before .NET 6 this was the default, and back then the exception was not even logged (see Microsoft's [.NET 6 breaking change note](https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/6.0/hosting-exception-handling)).

### The loop ends without an exception: no log line at all

If `ExecuteAsync` simply returns, `StopHost` does nothing. The host [acts only on an exception](https://github.com/dotnet/runtime/blob/v10.0.16/src/libraries/Microsoft.Extensions.Hosting/src/Internal/Host.cs#L174-L205), so the process keeps running without its consumer and logs nothing. In a separate test on Microsoft.Extensions.Hosting 10.0.16, the host wrote no log entry at any level in the 2 seconds after `ExecuteAsync` returned, and the other service kept running.

An easy way to get there is a `catch (OperationCanceledException)` around the loop, meant for shutdown. An `HttpClient` timeout [throws that type too](https://learn.microsoft.com/en-us/dotnet/fundamentals/networking/http/httpclient), so one slow call ends the consumer: in the same test, a 300 ms `HttpClient` timeout did that without a log entry. Add `when (stoppingToken.IsCancellationRequested)` to that catch. The timeout is then logged and stops the host, so also catch timeouts inside the loop.

### What to do

- Catch exceptions inside the loop. When the database or the network is down, wait and retry the same message until it is back. With Kafka, `Seek` back to it before the next `Consume`: otherwise you get the message after it, and [committing that one skips the failed one](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html#the-trap-a-success-after-a-failure-commits-past). A wait longer than `max.poll.interval.ms` (5 minutes by default) costs the consumer its partitions, and the next `Consume` throws. Keep that call inside the `try` as well ([tested here](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html)), or [pause and keep polling](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html#fix). Send a bad message to a [dead-letter](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html) path. Only an error that the consumer cannot recover from, such as a fatal Kafka client error, should escape the loop.
- Keep `StopHost` and make sure a fatal error exits non-zero.
- If you use `Ignore`, a health check has to watch each consumer's `ExecuteTask`, or the time of its last successful poll.

## Blocking before the first await no longer blocks startup in .NET 10

A classic Kafka bug: `ExecuteAsync` starts with `consumer.Consume(stoppingToken)`, a blocking call, before any `await`. In older versions, the code before the first await ran during host startup. A consumer with nothing to read therefore held up every service registered after it, including the web server.

The test service blocks for 3 seconds before its first await:

```
host.StartAsync took 0.00 s; the service registered after it started at 0.00 s
```

On .NET 10 startup is not held up. This is a deliberate change, documented as ["BackgroundService runs all of ExecuteAsync as a Task"](https://learn.microsoft.com/en-us/dotnet/core/compatibility/extensions/10.0/backgroundservice-executeasync-task): all of `ExecuteAsync` now runs on a background thread. I did not rerun the test on an older runtime.

**The same change hides startup failures.** In a separate check, a service that threw before its first `await`, as with a bad consumer setting, crashed the process on .NET 9 but let it exit with code 0 on .NET 10. To fail at startup again, override `StartAsync` and check the settings there, before you call `base.StartAsync`. An exception at that point [aborts the host's startup](https://github.com/dotnet/runtime/blob/v10.0.16/src/libraries/Microsoft.Extensions.Hosting/src/Internal/Host.cs#L120-L133) (from the [change note](https://learn.microsoft.com/en-us/dotnet/core/compatibility/extensions/10.0/backgroundservice-executeasync-task)). In a separate test, `host.StartAsync` threw the exception from the override, and the service registered after it was not started. With the same check at the top of `ExecuteAsync`, the start succeeded and the host stopped afterwards.

If your service still targets .NET 8 or 9, make `await Task.Yield()` the very first line of `ExecuteAsync`, before building the consumer or calling `Subscribe`, which can block too. Alternatively, wrap the loop in `Task.Run`.

Either way, a blocking `Consume` occupies a thread-pool thread while it waits. That is fine for one consumer. If you run many, give each one a dedicated thread instead: write a synchronous loop, and in `ExecuteAsync` return `Task.Factory.StartNew(() => Loop(stoppingToken), stoppingToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)`. `Loop` must not be `async`: it would leave its thread at the first real `await`, and the host would then not wait for it or see its exceptions. A plain `new Thread` is worse: the host does not wait for it at shutdown, and an exception in it ends the process at once (from the .NET source, not tested).

## Shutdown while a message is being handled

A Kafka consumer with `EnableAutoCommit = false`, in a `BackgroundService`, receives one message. It handles it for 8 seconds, awaiting the handler inside the loop, then commits it. One second into the handling, the test calls `host.StopAsync()`. In an app started with `Run`, that is what a SIGTERM from Kubernetes triggers. I ran three variants.

### Timeout too short (3 s): the message is not committed and the consumer is not closed

The handler ignores the stopping token.

```
StopAsync called at 1.0 s, returned at 4.0 s
handler finished: not yet; offset committed: no
(the abandoned loop finished the handler at 8.0 s, committed, and only then closed the consumer)
```

The host waits up to `ShutdownTimeout` and then stops anyway. The loop is not stopped, only left behind.

In a real process, `Main` returns at that point and the process exits. [In a container test](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do) the exit code was 0, so it looks like a clean stop. Two things go wrong:

- The handler dies partway through, and the next instance gets the same message again from the committed offset. That is a duplicate at best, or work left half done, which is why handlers [have to be idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) anyway.
- Because the consumer never closed, it never left the group. The partition waits for the session timeout (45 s by default in librdkafka) before anyone else gets it.

In the test the process kept running, so the abandoned loop went on to commit at 8 s. In production, whether that happens depends on how quickly the process exits.

### Timeout long enough (15 s): the handler finishes and commits

The same handler, still ignoring the token.

```
StopAsync called at 1.0 s, returned at 8.0 s
handler finished at 8.0 s; offset committed: yes (group offset 1)
```

With enough time, the host waits for the service's `ExecuteAsync` task to complete. Here that includes the handler, because the loop awaits it, commits, and then exits on the cancelled token. Nothing would be redelivered.

Work that is not awaited inside that task is not waited for: fire-and-forget handlers, or messages handed to a `Channel` with its own workers.

The timeout has to be longer than your slowest handler. The default of 30 seconds is fine for most, but not for a handler that calls a slow external service with a long retry policy. Set it in `Program.cs`, here to 60 seconds (the test uses the same line with 3 and 15):

```csharp
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(60));
```

On Kubernetes, [raise the grace period too](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html#kubernetes-can-kill-the-pod-before-shutdowntimeout), or the pod is killed after 30 seconds.

**With several consumers, the timeout is shared.** By default the host stops services one after another, and the next one keeps consuming until its turn; `HostOptions.ServicesStopConcurrently = true` (.NET 8 and later) stops them together.

### The handler stops on the token: fastest, but the work is thrown away

```
StopAsync called at 1.0 s, returned at 1.0 s
handler cancelled at 1.0 s; offset committed: no; consumer closed at 1.0 s
```

The message is not committed, so the next instance handles it again from the start. That is right for an idempotent handler and for work that is safe to cancel.

### The middle ground: finish within a budget

For a handler with side effects, cancelling halfway can be worse than finishing. I tested this one separately, with a real SIGTERM one second into an 8-second handler. With a budget of 10 seconds the handler finished, the message was committed, and the next instance went on with the next message at once. With 5 seconds it was cancelled after 6 of its 8 steps, and the next instance got the same message within 0.2 seconds.

To build it:

- When `stoppingToken` fires, stop calling `Consume`.
- Give the current handler its own `CancellationTokenSource`, and start its budget only at that moment: `using var reg = stoppingToken.Register(() => own.CancelAfter(budget));`. A budget that starts with the handler also cancels slow messages when nothing is stopping. Keep the budget well below `ShutdownTimeout`.
- Create `own` and `reg` for each message, `reg` last, so that the callback is removed before `own` is disposed. Otherwise every handled message leaves a callback behind, and at shutdown each one throws on its disposed source.
- If the handler finished, commit. Close the consumer in either case and return.

The handler must not get `stoppingToken` itself, or the "finish" part never happens. It must obey its own token: when it did not, the host gave up at `ShutdownTimeout`, the consumer was never closed, and the next instance waited 43 seconds.

## Kubernetes can kill the pod before ShutdownTimeout ends

Kubernetes gives a terminating pod a grace period, [by default 30 seconds](https://kubernetes.io/docs/concepts/workloads/pods/pod-termination/), before it sends SIGKILL. The clock starts when the pod is marked for termination. A `preStop` hook runs inside that period, and SIGTERM comes only after it.

The host's `ShutdownTimeout` starts only at SIGTERM. So a 10-second `preStop` sleep leaves about 20 seconds before SIGKILL, less than the default 30-second `ShutdownTimeout`.

Make `terminationGracePeriodSeconds` at least the `preStop` time plus `ShutdownTimeout` plus a margin. Keep the handler's budget below `ShutdownTimeout`, so that the consumer is closed in time; as the 3-second variant shows, hitting the timeout can leave it open.

One exception: with static membership (`group.instance.id`), closing does not leave the group at all. The partition waits for the session timeout by design.

## Checklist

- [ ]  Exceptions are caught inside the consumer loop, and an outage is waited out there, with the same message tried again; only an error that the consumer cannot recover from reaches the host.
- [ ]  A faulted consumer either stops the host with a non-zero exit code, or a health check notices it.
- [ ]  On .NET 8 or 9, the first line of `ExecuteAsync` yields before anything blocking.
- [ ]  Every handler is awaited inside `ExecuteAsync`, with a deliberate shutdown policy: finish within a budget and commit, or cancel, with auto-commit off and an idempotent handler. With the default auto-commit, a cancelled message can be lost.
- [ ]  The handlers' shutdown budgets, added up if consumers stop one after another, fit in `ShutdownTimeout`, so every consumer gets closed.
- [ ]  `terminationGracePeriodSeconds` is at least the `preStop` time plus `ShutdownTimeout` plus a margin, and `ShutdownTimeout` is longer than the slowest handler (the sum, if several consumers stop one after another).

All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

The Kafka version, with real signals: [without Close() the partition stalled 44 s, and a SIGKILL under auto-commit lost a message](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html).

What Hangfire does on shutdown: [it re-queued the running job and ran it again within 0.1 s of the restart](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
