# Hangfire with PostgreSQL: when a background job runs twice (killed worker, job longer than the invisibility timeout, shutdown, retries), measured

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with a PostgreSQL Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html
- Summary: By default Hangfire.PostgreSql starts an unfinished job again after 30 minutes, even if still running. With sliding invisibility, a slow job ran once.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a PostgreSQL Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Hangfire.Tests/HangfireDuplicateExecutionTests.cs)

A Hangfire job sends an e-mail, then the process dies. Does the job run again? On which server, and how long after? And what about a job that is just slow, or a deploy that stops the app halfway through a job?

**In each of these cases the job body can run again, from the start.** With Hangfire.PostgreSql's default settings:

- **Killed worker:** any live worker runs the job after the invisibility timeout, 30 minutes by default.
- **Slow job, nothing crashed:** a job that runs longer than that timeout is started a second time while the first copy is still running.
- **Graceful shutdown:** a job that honours its `CancellationToken` is re-queued at once and runs again when a server is up. A job that ignores it and does not end within 15 seconds waits as long as after a crash.
- **A job that throws:** it is retried up to 10 times, so it can run 11 times.

So make every job safe to run twice, also at the same time. Then set `UseSlidingInvisibilityTimeout = true`, which is off by default: with it on, the slow job ran once.

I counted the runs with Hangfire.Core 1.8.25 and Hangfire.PostgreSql 1.21.1 on PostgreSQL 17. The tests of the first two cases used a 10-second timeout; the 30 minutes come from the source.

## The results

| Scenario | Setting | Side effects | Second run started | End state |
|---|---|---|---|---|
| Worker killed mid-job | sliding off, timeout 10 s (default 30 min) | **2** | 7.0 to 7.1 s after the kill (10.1 to 10.2 s after the first run started) | Succeeded, by B |
| Worker killed mid-job | sliding on, timeout 10 s (default 30 min) | **2** | 10.0 to 10.1 s after the kill | Succeeded, by B |
| 25 s job, ignores token | sliding off, timeout 10 s (default 30 min) | **2, overlapping** | 10.1 to 10.2 s after the first, while it was still running | Succeeded, while the second copy still ran for 10.1 to 10.2 s more |
| 25 s job, honours token | sliding off, timeout 10 s (default 30 min) | **7 in each run**, never finished | a new run every 10.1 to 10.9 s, each cancelling the one before | Processing, when the test stopped it |
| 25 s job, ignores token | sliding on, timeout 10 s (default 30 min) | **1** | never | Succeeded |
| Graceful `StopAsync`, then restart | 30-min timeout, sliding off (polling 1 s) | **2** | within 0.1 s of the restart | Succeeded |
| Throws, 3 retries of 2, 4, 6 s | `SchedulePollingInterval` 1 s | **4** | gaps of 1.95–1.98, 4.01–4.02 and 6.01–6.02 s | Failed |

## What to do

- **Make every job idempotent.** Hangfire says so, and in this test every failure I set up ran the body at least twice. Record that the effect was done under a unique key, such as an order id, in the same transaction as the job's own changes. A check at the start is not enough on its own: two copies running at once can both pass it. For a call to another system, send it the same key. If it has no keys, as with most e-mail, [record the call before and after](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#downstream-keys). See [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html); the same pattern works for jobs.

- **Turn on `UseSlidingInvisibilityTimeout`** with Hangfire.PostgreSql. With it on, a slow job on a healthy server ran once. With it off, a job longer than the invisibility timeout was started again while it was still running. [The option exists from 1.20.9](https://github.com/hangfire-postgres/Hangfire.PostgreSql/blob/1.20.9/src/Hangfire.PostgreSql/PostgreSqlStorageOptions.cs); on an older package, upgrade first (from the source; I tested 1.21.1 only). The option does not help with `IsLightweightServer`, and it can fail with [Npgsql's legacy timestamp switch](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html#legacy-timestamp-switch).

- **Then lower `InvisibilityTimeout`.** With sliding on, it is about how long a crashed job waits (longer with a backlog) before another worker takes it. The default 30 minutes is a long time for a job to sit in Processing after a crash. Do this in a second deploy: the timeout of the server that *fetches* decides, so new servers would take jobs that old ones, still without sliding, have been running for longer than the new timeout. In five runs, a new server with a 5-second timeout started such a job a second time while the old server still ran it. The keep-alive runs every timeout / 5, so a few minutes is a reasonable trade.

  I tested these lines with two servers and a job of 6 minutes 40 seconds, longer than the timeout. The job ran once in all six runs. Choose your own minutes:

  ```csharp
  builder.Services.AddHangfire(c => c.UsePostgreSqlStorage(
      o => o.UseNpgsqlConnection(connectionString),
      new PostgreSqlStorageOptions
      {
          UseSlidingInvisibilityTimeout = true,             // default false
          InvisibilityTimeout = TimeSpan.FromMinutes(5),    // second deploy; default 30 min
      }));
  ```

- **If you keep sliding off, keep the timeout far above your longest job.** Otherwise you get two copies at once, or more with more idle workers. A job that honours its token is worse off: it is restarted and cancelled forever.

- **Take a `CancellationToken` and pass it on.** On shutdown it was cancelled after 0.5 s and the job was re-queued at once. Let the `OperationCanceledException` leave the job: if you catch it and return, Hangfire marks the job Succeeded and the rest of the work is never done. In a separate test, a job that did this stopped after 3 of 10 steps, was Succeeded, and the next server did not start it again. Without the `catch`, the next server ran it again from the start and finished it (6 runs each). A job without one does not hear about the shutdown. If it ends within `BackgroundJobServerOptions.ShutdownTimeout`, 15 s by default, that is fine: it ran once. If it needs longer, the process exits, and the job waits as long as after a crash: the second run started about 37 seconds after the shutdown signal, the same as after a `SIGKILL` (sliding on, a 40-second `InvisibilityTimeout`, 3 runs each).

- **Keep `InvisibilityTimeout` well above `ShutdownTimeout`.** The keep-alive stops at the shutdown signal, not when the process ends. With a shorter timeout, another server could start the job while the first copy is still finishing (by reasoning, not tested).

- **Do not trust "Succeeded" as "nothing is running" when a job outlives the invisibility timeout.** In scenario 2, the job was Succeeded while a second copy ran for 10 more seconds.

- **Set retries per job.** The default is 10 retries over 4.3 to 4.7 hours. For a job with a side effect that cannot be made idempotent, `[AutomaticRetry(Attempts = 0)]` stops the retries, as the docs show. That does not stop the crash and shutdown re-runs above.

- **Do not count on `[DisableConcurrentExecution]` for long jobs.** It takes a lock before the job body runs. In Hangfire.PostgreSql that lock is a row with a start time, and another worker that wants it [deletes the row once it is older than `DistributedLockTimeout`](https://github.com/hangfire-postgres/Hangfire.PostgreSql/blob/1.21.1/src/Hangfire.PostgreSql/PostgreSqlDistributedLock.cs), 10 minutes by default. So a longer job can still get a second copy next to it, unless you set `DistributedLockTimeout` above your longest job. The price: that option is for every Hangfire lock in this storage, so after a crash a lock can stay that long too, also [the one for scheduled jobs and retries](https://github.com/HangfireIO/Hangfire/blob/v1.8.25/src/Hangfire.Core/Server/DelayedJobScheduler.cs). And the attribute does not stop a second run after the first has ended. I tested this with 30-second jobs, five runs each. With `DistributedLockTimeout` at 10 seconds, the second job started after 10 seconds, next to the first. With 120 seconds, it waited. And with sliding off and a 5-second `InvisibilityTimeout`, one 20-second job with the attribute was run again and again, one run after the other. The effect on scheduled jobs and retries is from the source, not tested.

The same applies to your own background workers: see [BackgroundService exceptions and shutdown](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html).

## Why it happens: how Hangfire.PostgreSql hands out a job

Each enqueued job is a row in `hangfire.jobqueue`. A worker takes one with an `UPDATE ... SET fetchedat = NOW()` on a row picked with `FOR UPDATE SKIP LOCKED`, the same trick as in [a job queue built by hand](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html). Which rows can it pick? From [`PostgreSqlJobQueue.cs`](https://github.com/hangfire-postgres/Hangfire.PostgreSql/blob/1.21.1/src/Hangfire.PostgreSql/PostgreSqlJobQueue.cs) (simplified):

```
WHERE "queue" = ANY (@Queues)
AND ("fetchedat" IS NULL OR "fetchedat" < NOW() + INTERVAL '-{InvisibilityTimeout} SECONDS')
```

So a fetched row becomes visible again once `fetchedat` is older than `InvisibilityTimeout`. I found nothing else in either source that hands it back after a crash. The server watchdog only deletes dead servers' rows from the `server` table (`RemoveTimedOutServers` in [`PostgreSqlConnection.cs`](https://github.com/hangfire-postgres/Hangfire.PostgreSql/blob/1.21.1/src/Hangfire.PostgreSql/PostgreSqlConnection.cs)).

A worker that fetches a job accepts it if its state is Enqueued, Scheduled *or Processing* (`EligibleWorkerStates` in `Worker.cs`). A job that is still running somewhere else is in Processing, so a second worker will start it.

### Sliding invisibility is off by default, unlike with SQL Server

The defaults, from [`PostgreSqlStorageOptions.cs`](https://github.com/hangfire-postgres/Hangfire.PostgreSql/blob/1.21.1/src/Hangfire.PostgreSql/PostgreSqlStorageOptions.cs): `InvisibilityTimeout` 30 minutes, `QueuePollInterval` 15 seconds, `UseSlidingInvisibilityTimeout` **false**.

In Hangfire.SqlServer 1.8.25, `SlidingInvisibilityTimeout` is set to 5 minutes by default, so it is on ([`SqlServerStorageOptions.cs`](https://github.com/HangfireIO/Hangfire/blob/v1.8.25/src/Hangfire.SqlServer/SqlServerStorageOptions.cs)), and its old `InvisibilityTimeout` is marked obsolete.

With `UseSlidingInvisibilityTimeout = true`, a background process refreshes `fetchedat` for every running job, every `InvisibilityTimeout / 5` ([`PostgreSqlFetchedJob.cs`](https://github.com/hangfire-postgres/Hangfire.PostgreSql/blob/1.21.1/src/Hangfire.PostgreSql/PostgreSqlFetchedJob.cs), [`PostgreSqlHeartbeatProcess.cs`](https://github.com/hangfire-postgres/Hangfire.PostgreSql/blob/1.21.1/src/Hangfire.PostgreSql/PostgreSqlHeartbeatProcess.cs)). The option's comment warns that it does not work with `IsLightweightServer`, because that server does not run the storage's background processes.

### Npgsql's legacy timestamp switch can break the keep-alive

This happens with `Npgsql.EnableLegacyTimestampBehavior` on and the process and the PostgreSQL session in different time zones. The keep-alive [looks for the `fetchedat` it read](https://github.com/hangfire-postgres/Hangfire.PostgreSql/blob/1.21.1/src/Hangfire.PostgreSql/PostgreSqlFetchedJob.cs#L162), but the value is sent back shifted (users explain it in [issue 407](https://github.com/hangfire-postgres/Hangfire.PostgreSql/issues/407)). In a separate test, with the process in Amsterdam and the database in UTC, the 25-second job ran twice with sliding on, in 5 of 5 runs. Finished jobs also stayed in `jobqueue`, sliding on or off. With sliding on and the switch off, or both sides in UTC, neither happened.

With sliding on, the log warns: "was fetched by another worker, will not execute keep alive".

- **Best fix: drop the switch, after testing the whole application.** It is not only for Hangfire: writing a `DateTime` that is not UTC to `timestamptz` then throws, values are read back in UTC, and [a new EF Core migration can change column types](https://www.npgsql.org/efcore/release-notes/6.0.html#major-changes-to-timestamp-mapping).
- **If you cannot:** run the process in UTC and add `Timezone=UTC` to a connection string that only Hangfire uses. Check code that uses `DateTime.Now` or local time first.
- **Either way, stop all old Hangfire servers before you start the new ones.** Lock times can shift too: in my test, a UTC session took a lock that an Amsterdam session still held.

## The setup

Each job writes one row to an `executions` table as its first statement. That row is the side effect: think of the e-mail or the payment. Rows are never deleted, so the number of rows is the number of times the job body ran. The job then waits, ignoring or honouring the `CancellationToken` Hangfire passes in:

```
public static async Task Hold(string key, int firstHoldSeconds, int laterHoldSeconds,
    bool honourToken, PerformContext context, CancellationToken token)
{
    var (id, number) = await Effects.StartAsync(key, ServerName(context)); // the side effect
    var hold = TimeSpan.FromSeconds(number == 1 ? firstHoldSeconds : laterHoldSeconds);
    if (honourToken) await Task.Delay(hold, token);
    else await Task.Delay(hold);
    ...
}

var options = new PostgreSqlStorageOptions
{
    QueuePollInterval = TimeSpan.FromSeconds(1),       // default 15 s
    InvisibilityTimeout = TimeSpan.FromSeconds(10),    // default 30 min
    UseSlidingInvisibilityTimeout = sliding,           // default false
};
```

Each server runs in a generic host with `AddHangfire` and `AddHangfireServer` (Hangfire.NetCore 1.8.25) and has one worker. I shortened three settings: `QueuePollInterval` 1 s, `SchedulePollingInterval` 1 s (default 15 s), and `InvisibilityTimeout` 10 s in scenarios 1 and 2. Scenarios 3 and 4 keep the 30-minute default. The four scenarios:

1. **Killed worker.** Server A runs in a child process. While the job runs, 3 seconds after its side effect, the test kills A with SIGKILL and starts server B. With sliding off and on.
2. **Slow job, healthy servers.** The job takes 25 s, longer than the 10 s timeout. A runs it; B is idle. Sliding off and on, and sliding off with a job that honours its token. Watched until the job is done, or until 70 s have passed since B started.
3. **Graceful shutdown.** `IHost.StopAsync()` while a job that honours its token runs, then a restart.
4. **A job that throws** every time, with `[AutomaticRetry(Attempts = 3, DelaysInSeconds = new[] { 2, 4, 6 })]`. And five jobs with no attribute, to read the delay the default picks.

All 7 cases passed in six runs, each on its own GitHub machine, of [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Hangfire.Tests/HangfireDuplicateExecutionTests.cs). Each run took about 3.5 minutes. The numbers of these four scenarios are from those six runs.

## 1. A killed worker: the job runs again, after the invisibility timeout

A was killed 3 seconds into the job, after its side effect. At that moment the job was in Processing and its queue row still had `fetchedat` set, so it was invisible to other workers. Nothing happened until the invisibility timeout ran out. Then B fetched the job, ran it from the start and marked it Succeeded. Two side effects in every run.

- **With sliding off, the clock starts at the fetch**, not at the kill. The second run started 10.1 to 10.2 s after the first run started, which was 7.0 to 7.1 s after the kill.
- **With sliding on, it starts at the last keep-alive.** The second run started 10.0 to 10.1 s after the kill.

No warning or error was logged by Hangfire on B. The only trace is the state history: `Processing(a)`, then `Processing(b)`.

**To see whether this happened to one of your jobs**, look at that history. Two Processing states in a row, with nothing between them, mean a second worker took the job without a failure being recorded. A graceful shutdown leaves the same trace, with the second one right after a restart. Two different job ids mean that the job was enqueued twice, for example by a retried request or a redelivered message. The settings on this page do not help then; the unique key does. After a normal retry there is a Scheduled or Enqueued state in between.

I measured with 10 seconds. The default is 30 minutes, and the SQL above is the same, so with defaults a crashed job should wait up to 30 minutes plus the queue poll interval before it runs again. With a backlog it waits longer, because jobs that were never fetched go first (`ORDER BY "fetchedat" NULLS FIRST`, from the source). I tested neither.

## 2. A slow job with sliding off: started again while it is still running

This is the one that surprised me. Nothing crashed. Two healthy servers, a 25-second job, a 10-second invisibility timeout, sliding off (the default).

After 10.1 to 10.2 s, B fetched the job and started it, while A was still running it. Two copies of the job body ran at the same time.

A's token was cancelled at 15.0 s, in every run. Hangfire's cancellation watcher checks every 5 s (`CancellationCheckInterval`) whether the job's state still belongs to this server and worker ([`ServerJobCancellationToken.cs`](https://github.com/HangfireIO/Hangfire/blob/v1.8.25/src/Hangfire.Core/Server/ServerJobCancellationToken.cs)). It now said `Processing(b)`, so A's run was aborted. What came next depends on the job.

### A job that ignores its token: "Succeeded" while a copy still runs

A finished at 25.0 s, and Hangfire marked the job Succeeded. B's copy was still running and finished 10.1 to 10.2 s later. Two side effects.

Hangfire could do that because, when a run ends, `Worker.cs` only expects the job to be in a state named Processing. It does not check which server that Processing belongs to (the check is by name in [`BackgroundJobStateChanger.cs`](https://github.com/HangfireIO/Hangfire/blob/v1.8.25/src/Hangfire.Core/States/BackgroundJobStateChanger.cs)).

### A job that honours its token: it never finishes

Every 10.1 to 10.9 seconds the other server fetched the job again and started a new run, and the watcher cancelled the previous one 2 to 5 seconds later. There were 7 runs in each test run, and each one wrote its side effect again. As long as each run takes longer than the timeout, the job is restarted and cancelled forever. As the test prints it (one run, shortened):

```
Long job: UseSlidingInvisibilityTimeout=False, InvisibilityTimeout 10.0 s, job holds 25 s
  and honours its CancellationToken; servers A and B, one worker each
  B started at 0.1 s; watched until 70.3 s (t0 = enqueue), 70.2 s after B started: 7 runs;
    queue row, fetchedat set (invisible); state Processing
  run 1 on a: started 0.0 s, ended 15.0 s (cancelled), token cancelled at 15.0 s
  run 2 on b: started 10.1 s, ended 25.1 s (cancelled), token cancelled at 25.1 s
  run 3 on a: started 21.0 s, ended 35.0 s (cancelled), token cancelled at 35.0 s
  run 4 on b: started 31.1 s, ended 45.1 s (cancelled), token cancelled at 45.1 s
  run 5 on a: started 42.0 s, ended 55.0 s (cancelled), token cancelled at 55.0 s
  run 6 on b: started 52.1 s, ended 65.1 s (cancelled), token cancelled at 65.1 s
  run 7 on a: started 63.0 s, ended 70.8 s (cancelled), token cancelled at 70.8 s
  history: Enqueued 0.0 s, Processing(a) 0.0 s, Processing(b) 10.1 s, Processing(a) 21.0 s,
    Processing(b) 31.1 s, Processing(a) 42.0 s, Processing(b) 52.1 s, Processing(a) 63.0 s
```

The test stops watching once 70 s have passed after B started; its last check ended 70.0 to 70.2 s after B started.

### With sliding on: one run

The keep-alive kept the row invisible. One run, Succeeded, no second fetch, in all six runs.

### More idle workers, more copies

Each server here had one worker, so at most two copies could run at once. The row becomes visible again one timeout after the latest fetch, and any idle worker can take it, also one on the same server. I did not measure that.

With the default 30 minutes, the same SQL means a job that runs longer than 30 minutes on a healthy server should be started a second time. I did not run a 30-minute job.

## 3. Graceful shutdown: cancelled, re-queued at once, run again on restart

Hangfire logged: "Worker stop requested while processing background job '1'. It will be re-queued." After the stop, the job was still in the Processing state, but its queue row had `fetchedat` set back to NULL. So the 30-minute timeout did not matter. While no server was up, nothing ran. When the app started again, the job ran again within 0.1 s of the restart, from the start, and succeeded. Two side effects.

So a deploy that stops a job halfway runs it again, as the docs promise.

`StopAsync()` returned after 0.5 s, and the job's token was cancelled 0.5 s after `StopAsync()` was called, in every run. That matches the source: the hosted service ([`BackgroundJobServerHostedService.cs`](https://github.com/HangfireIO/Hangfire/blob/v1.8.25/src/Hangfire.NetCore/BackgroundJobServerHostedService.cs)) calls `SendStop()`, which cancels the "stopped" token after `StopTimeout`, 500 ms by default ([`BackgroundProcessingServer.cs`](https://github.com/HangfireIO/Hangfire/blob/v1.8.25/src/Hangfire.Core/Server/BackgroundProcessingServer.cs), [`BackgroundProcessingServerOptions.cs`](https://github.com/HangfireIO/Hangfire/blob/v1.8.25/src/Hangfire.Core/Server/BackgroundProcessingServerOptions.cs)). The job's token is linked to that one.

## 4. Retries: Attempts = 3 means 4 runs

With `Attempts = 3` the job ran 4 times: the first run and 3 retries. Then it went to Failed. Each retry is a new run from the start, so 4 side effects.

### By default: 10 retries over 4.3 to 4.7 hours

From [`AutomaticRetryAttribute.cs`](https://github.com/HangfireIO/Hangfire/blob/v1.8.25/src/Hangfire.Core/AutomaticRetryAttribute.cs): `DefaultRetryAttempts = 10`, and the delay for attempt *n* is `(n - 1)^4 + 15 + random.Next(30) * n` seconds. By that formula, all ten retries take about 4.3 to 4.7 hours in total, and by the same source a job that keeps failing runs 11 times.

For the first retry the formula gives 15 to 44 seconds. The jobs with no attribute, five per run, were scheduled 15 to 43 s out, each with the reason "Retry attempt 1 of 10".

### A retry can come slightly early, or later than its delay

For delays of 2, 4 and 6 s, the gaps were 1.95 to 1.98, 4.01 to 4.02 and 6.01 to 6.02 s.

- **Early:** the scheduled time is stored as whole Unix seconds (`JobHelper.ToTimestamp`, used by [`ScheduledState.cs`](https://github.com/HangfireIO/Hangfire/blob/v1.8.25/src/Hangfire.Core/States/ScheduledState.cs)).
- **Late:** the scheduler only polls every `SchedulePollingInterval`. I set that to 1 s, and no retry was more than 0.02 s late. With the 15-second default a retry can be later.

So the test only asserts that each gap is at least the delay minus 1 s; it sets no upper bound.

## What the docs say

Hangfire is upfront about all this:

- **Jobs must be safe to run again:** "Reentrancy means that a method can be interrupted in the middle of its execution and then safely called again. The interruption can be caused by many different things (i.e. exceptions, server shut-down), and Hangfire will attempt to retry processing many times." The example is an e-mail job that checks whether it was already sent. ([Hangfire best practices](https://docs.hangfire.io/en/latest/best-practices.html))
- **Crashes:** "Hangfire can handle even unexpected process terminations, and will retry interrupted jobs automatically." ([processing background jobs](https://docs.hangfire.io/en/latest/background-processing/processing-background-jobs.html))
- **Shutdown:** cancellation tokens tell a job "when a shutdown request was initiated, or job performance was aborted. In the former case the job will be automatically put back to the beginning of its queue, allowing Hangfire to process it after restart." ([using cancellation tokens](https://docs.hangfire.io/en/latest/background-methods/using-cancellation-tokens.html))
- **Exceptions:** `AutomaticRetryAttribute` "is applied globally to all methods and have 10 retry attempts by default". ([dealing with exceptions](https://docs.hangfire.io/en/latest/background-processing/dealing-with-exceptions.html))
- **The source:** in [`Worker.cs`](https://github.com/HangfireIO/Hangfire/blob/v1.8.25/src/Hangfire.Core/Server/Worker.cs), once a job is in the Processing state: "there are no guarantees that it was performed. We need to re-queue it even it was performed to guarantee that it was performed AT LEAST once."

## What this test does not cover

- Other versions than Hangfire.Core and Hangfire.NetCore 1.8.25, Hangfire.PostgreSql 1.21.1, Npgsql 10.0.2 and PostgreSQL 17, on one database. Other storages (SQL Server, Redis) have their own fetch logic, and I did not test them.
- The default timings. I used an `InvisibilityTimeout` of 10 s (40 s in the separate shutdown test, 5 minutes in the six runs of the set-up to copy) and 1 s polling. The 30-minute behaviour is read from the SQL, not measured.
- `UseNativeDatabaseTransactions = false`, which uses a different fetch query (`Dequeue_UpdateCount`), and `EnableLongPolling`.
- What happens when the host's own shutdown timeout runs out before Hangfire's.
- More than one worker per server, or more than one job at a time.
- Recurring jobs, continuations and batches.
- A database outage or a network split between a server and PostgreSQL, where the keep-alive cannot reach the database.
- Machines other than GitHub's (4 virtual processors). On yours, the timings can differ.

More: [a PostgreSQL job queue with SKIP LOCKED](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html), [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) and [BackgroundService exceptions and shutdown](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html).

Correction, 25 December 2026: the first version gave seconds from two runs on my own machine, some of them up to 3 s longer. The clock of that virtual machine jumps now and then, which may be the cause. The seconds of the four scenarios are now from six runs on GitHub's machines. The conclusions are the same.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
