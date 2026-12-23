# BackgroundService message consumers in .NET 10: exceptions, startup and graceful shutdown, tested

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Tested: Tested on .NET 10.0.16; shutdown with Confluent.Kafka 2.16 on a real broker (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html
- Summary: Tested on .NET 10: one unhandled exception stopped the whole host with exit code 0, blocking before the first await no longer delays startup, and a Kafka consumer stopped mid-message was left uncommitted and still in its group when ShutdownTimeout ran out before the handler finished.

Duong Quang Hung · 17 December 2026 · Tested on .NET 10.0.16; shutdown with Confluent.Kafka 2.16 on a real broker (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/BackgroundServiceTests.cs)

Many .NET message consumers run as a `BackgroundService`: a loop in `ExecuteAsync` that reads a message, handles it and commits it. The host around that loop decides three things that matter for reliability:

- what happens when the loop throws;
- whether a blocking call at the top of the loop holds up startup;
- what happens to the message being handled when the service is told to stop.

I tested all three on .NET 10 (runtime 10.0.16), in [one test class](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/BackgroundServiceTests.cs). The exception and startup tests use plain hosted services. The shutdown test uses a Confluent.Kafka consumer on a real broker. Every result below was the same in each run, which is to be expected, since most of the timings come from fixed delays in the test.

## The defaults

```
ShutdownTimeout default: 30 s
BackgroundServiceExceptionBehavior default: StopHost
```

## An unhandled exception stops the whole host, with exit code 0

The test host runs two services. A heartbeat ticks every 100 ms, and a second service throws one second after starting. The host is started with `RunAsync`, as a normal `Program.cs` would. A small logger provider captures errors, and the test reads `Environment.ExitCode` after the run.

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

With the default, one consumer's bug stops the whole host. The healthy heartbeat stops too: not because it failed, but because the host cancels every service's token when it shuts down.

That is usually what you want, with one catch the test shows: **the exit code is still 0**.

That is .NET 10 and earlier. From .NET 11, `RunAsync` fails with the service's exception and the process typically exits non-zero ([.NET 11 breaking change note](https://learn.microsoft.com/en-us/dotnet/core/compatibility/extensions/11/ihost-runasync-stopasync-throw-backgroundservice-failure)). I did not rerun the test on .NET 11.

- A Kubernetes Deployment restarts the container anyway, because its restart policy is `Always`.
- A Kubernetes Job, `restartPolicy: OnFailure`, or systemd's `Restart=on-failure` sees a clean exit and does not restart it.
- A dashboard shows "Completed", not "Error".

If anything depends on the exit code and you are on .NET 10 or earlier, set it yourself: catch the fatal exception in the loop, set `Environment.ExitCode = 1`, and rethrow.

With `Ignore` the exception is logged once, and that is all. Nothing restarts the consumer, the process keeps running, and its health checks will presumably stay green unless one of them looks at the consumer. After the one log line, the only sign is a growing consumer lag. Before .NET 6 this was the default, and back then the exception was not even logged (see Microsoft's [.NET 6 breaking change note](https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/6.0/hosting-exception-handling)).

What to do:

- Catch exceptions per message inside the loop, and send the failed message to a retry or [dead-letter](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html) path. Only infrastructure failures should escape the loop.
- Keep `StopHost` and make sure a fatal error exits non-zero.
- If you use `Ignore`, a health check has to watch each consumer's `ExecuteTask`, or the time of its last successful poll.

## Blocking before the first await no longer blocks startup in .NET 10

A classic Kafka bug: `ExecuteAsync` starts with `consumer.Consume(stoppingToken)`, a blocking call, before any `await`. In older versions, the code before the first await ran during host startup. A consumer with nothing to read therefore held up every service registered after it, including the web server.

The test service blocks for 3 seconds before its first await:

```
host.StartAsync took 0.00 s; the service registered after it started at 0.00 s
```

On .NET 10 startup is not held up. This is a deliberate change, documented as ["BackgroundService runs all of ExecuteAsync as a Task"](https://learn.microsoft.com/en-us/dotnet/core/compatibility/extensions/10.0/backgroundservice-executeasync-task). Before it, the synchronous part ran on the main thread and blocked other services from starting. I did not rerun the test on an older runtime.

If your service still targets .NET 8 or 9, make `await Task.Yield()` the very first line of `ExecuteAsync`, before building the consumer or calling `Subscribe`, which can block too. Alternatively, wrap the loop in `Task.Run`.

Either way, a blocking `Consume` occupies a thread-pool thread while it waits. That is fine for one consumer. If you run many, give each one a dedicated thread instead, with `TaskCreationOptions.LongRunning` or `new Thread`.

## Shutdown while a message is being handled

A Kafka consumer in a `BackgroundService` receives one message. It handles it for 8 seconds, awaiting the handler inside the loop, then commits it. One second into the handling, the test calls `host.StopAsync()`. In an app started with `Run`, that is what a SIGTERM from Kubernetes triggers. I ran three variants.

### The handler ignores the stopping token, ShutdownTimeout 3 s

```
StopAsync called at 1.0 s, returned at 4.0 s
handler finished: not yet; offset committed: no
(the abandoned loop finished the handler at 8.0 s, committed, and only then closed the consumer)
```

The host waits up to `ShutdownTimeout` and then stops anyway. The loop is not stopped, only left behind. When `StopAsync` returned, the message had not been committed, and the consumer had not been closed either.

In a real process, `Main` returns at that point and the process exits, so two things go wrong:

- The handler dies partway through, and the next instance gets the same message again from the committed offset. That is a duplicate at best, or work left half done, which is why handlers [have to be idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) anyway.
- Because the consumer never closed, it never left the group. The partition waits for the session timeout (45 s by default in librdkafka) before anyone else gets it.

In the test the process kept running, so the abandoned loop went on to commit at 8 s. In production, whether that happens depends on how quickly the process exits.

### The handler ignores the token, ShutdownTimeout 15 s

```
StopAsync called at 1.0 s, returned at 8.0 s
handler finished at 8.0 s; offset committed: yes (group offset 1)
```

With enough time, the host waits for the service's `ExecuteAsync` task to complete. Here that includes the handler, because the loop awaits it, commits, and then exits on the cancelled token. Work that is not awaited inside that task is not waited for: fire-and-forget handlers, or messages handed to a `Channel` with its own workers. Here the message was committed and nothing would be redelivered.

The timeout has to be longer than your slowest handler. The default of 30 seconds is fine for most, but not for a handler that calls a slow external service with a long retry policy.

### The handler stops on the token

```
StopAsync called at 1.0 s, returned at 1.0 s
handler cancelled at 1.0 s; offset committed: no; consumer closed at 1.0 s
```

Passing `stoppingToken` into the handler gives the fastest shutdown, but it throws away the work in progress. The message is not committed, so the next instance handles it again from the start. That is right for an idempotent handler and for work that is safe to cancel.

For a handler with side effects, cancelling halfway can be worse than finishing. The middle ground, which I did not test here:

- When `stoppingToken` fires, stop calling `Consume`.
- Give the current handler its own `CancellationTokenSource` with a budget well below `ShutdownTimeout`.
- Commit, close the consumer and return.

The handler must not get `stoppingToken` itself, or the "finish" part never happens.

## The Kubernetes catch

Kubernetes gives a terminating pod a grace period, [by default 30 seconds](https://kubernetes.io/docs/concepts/workloads/pods/pod-termination/), before it sends SIGKILL. The clock starts when the pod is marked for termination. A `preStop` hook runs inside that period, and SIGTERM comes only after it.

The host's `ShutdownTimeout` starts at SIGTERM, so it always has less than the full grace period. A 10-second `preStop` sleep leaves about 20 seconds before SIGKILL, less than the default 30-second `ShutdownTimeout`.

Make `terminationGracePeriodSeconds` at least the `preStop` time plus `ShutdownTimeout` plus a margin. Make sure the consumer is closed even when the shutdown timeout is hit; as the 3-second variant shows, the timeout can leave it open.

One exception: with static membership (`group.instance.id`), closing does not leave the group at all. The partition waits for the session timeout by design.

## Checklist

- [ ]  Exceptions are caught per message inside the consumer loop; only infrastructure failures reach the host.
- [ ]  A faulted consumer either stops the host with a non-zero exit code, or a health check notices it.
- [ ]  On .NET 8 or 9, the first line of `ExecuteAsync` yields before anything blocking.
- [ ]  Every handler is awaited inside `ExecuteAsync`, with a deliberate shutdown policy: finish within a budget and commit, or cancel and rely on idempotency.
- [ ]  The consumer is closed on shutdown, even when `ShutdownTimeout` is hit.
- [ ]  `terminationGracePeriodSeconds` is at least the `preStop` time plus `ShutdownTimeout`, and `ShutdownTimeout` is longer than the slowest handler.

All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

The Kafka version, with real signals: [without Close() the partition stalled 44 s, and a SIGKILL under auto-commit lost a message](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html).

What Hangfire does on shutdown: [it re-queued the running job and ran it again within 0.1 s of the restart](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
