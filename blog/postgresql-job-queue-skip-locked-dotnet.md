# PostgreSQL as a job queue in .NET: FOR UPDATE SKIP LOCKED, measured

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Tested with Npgsql 10 on PostgreSQL 17 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html
- Summary: With 8 workers, SKIP LOCKED ran each of 400 jobs once, 4 to 8 times faster than FOR UPDATE. Select then update ran each job 5 to 7 times. C# worker included.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Tested with Npgsql 10 on PostgreSQL 17 (Testcontainers) · [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/PostgresQueueTests.cs)

A table with a `done` flag and a few background workers is often the simplest job queue a .NET service can have. It needs no extra infrastructure, and jobs are written in the same transaction as the data they belong to.

**Whether it works depends on one clause in the query that claims the next job: `for update skip locked`.**

```sql
select id from jobs where not done order by id limit 1 for update skip locked;
```

Keep that transaction open until the job is done. Eight workers, 400 jobs of 5 ms each, three ways to claim:

| Claim | Times the 400 jobs ran | Time | Result |
|---|---|---|---|
| Select, then update | 1,967 to 2,799 | - | Wrong: each job ran 5 to 7 times on average |
| `FOR UPDATE` | 400 | 3.28 to 4.58 s | Right but slow: one job at a time, and 2 to 4 workers never got one |
| **`FOR UPDATE SKIP LOCKED`** | 400 | 0.42 to 1.07 s | **Right and fast: 4 to 8 times faster** |

These are six runs with commits that wait for the disk. The sections below show runs without that wait, so their numbers differ.

I measured this with Npgsql on real PostgreSQL 17, in [one test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/PostgresQueueTests.cs) with three variants. No worker crashed and no job failed in it. For those cases, and for jobs that take minutes, read [what to know before using it](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html#before-using).

**When to use a table as the queue:**

- **A few kinds of jobs, and PostgreSQL is already there:** use a table with `SKIP LOCKED`.
- **You want schedules, retries and a dashboard:** use a library such as Hangfire, and know [when it runs a job twice](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html).
- **Several services need the same message, or you expect very many workers:** use a broker. A [Microsoft article](https://techcommunity.microsoft.com/blog/adforpostgresql/potential-consequences-of-using-postgres-as-a-job-queue/4514332) calls a table fine for simple jobs under 100 concurrent workers, as a rough guide. I tested eight.

## The setup

There is a table of 400 jobs and eight workers. Each worker loops:

1. Open a transaction.
2. Select the next unfinished job.
3. Do the job.
4. Mark it done and commit.
5. Stop when the select returns nothing. (A real worker waits and asks again.)

The work happens inside the transaction, which is what keeps a claimed job locked while it runs. Here the "job" is a 5 ms `Task.Delay`, so it costs the database nothing. The only difference between the variants is the select.

The test also counts how many jobs each worker ran, and records whether a worker stopped while jobs were still pending. In later runs some `SKIP LOCKED` workers did, most likely because the last few jobs were locked by other workers. Those workers finished them.

PostgreSQL ran with the Testcontainers defaults, which turn off `fsync`, `full_page_writes` and `synchronous_commit`, so commits did not wait for the disk. The numbers below are from six runs like that, and their results were close to identical every time. The table at the top is from six runs with all three settings on. The linked test now turns them on, so compare your own run with that table.

### Workers must overlap, or a broken queue passes the test

All eight connections are opened once before the clock starts. In my first two runs they were not. Opening a connection from cold in this Docker environment can take over a second, so one worker sometimes had the queue to itself for a while. In one of those runs the naive variant produced no duplicates at all, and in another the fast variant was as slow as the others. The runs below all have warm connections.

## Naive select, then update: nearly every job ran eight times

```sql
select id from jobs where not done order by id limit 1;
-- work
update jobs set done = true where id = @id;
```

```
3,178 to 3,196 executions of 400 jobs, 3.24 s
jobs per worker: 396 to 400 each
```

A plain `select` takes no lock, so nothing stops the other workers from reading a row while one worker is busy with it. In a real system that would be eight emails, eight charges or eight shipments.

Eight is the most a job can run here. After a worker commits, its own next select no longer sees that job, so no worker runs the same job twice. The maximum is 3,200 executions, and the runs got within 4 to 22 of it.

A stricter isolation level does not fix this. Under REPEATABLE READ the extra updates would fail with a serialization error, but only after the work had already run.

## FOR UPDATE: once each, one at a time, and some workers never get a job

```sql
select id from jobs where not done order by id limit 1 for update;
```

```
400 executions of 400 jobs, 3.20 s
jobs per worker, one run: 67, 0, 59, 0, 0, 108, 101, 65
another run:              53, 0, 73, 0, 122, 0, 57, 95
a third run:              44, 128, 0, 0, 0, 28, 106, 94
```

Each job ran once, but the eight workers worked as if they were one. They all want the same first row, so one gets the lock and the other seven wait for it. When the winner commits, PostgreSQL rechecks the row for each waiter, sees it no longer matches `not done`, and moves on to the next row. Every waiter now wants that next row, so they wait again.

The run took eight times longer than the next variant. With eight workers kept busy that equals the jobs running one after another, at about 8 ms each (the 5 ms job plus the database round trips; the commits did not wait for the disk). I worked that 8 ms out from the SKIP LOCKED run; I did not time a single worker separately.

In all three runs where I counted, three of the eight workers never got a single job. Waiting for a row lock is not a fair queue: a worker that wakes up and moves on to the next row competes for it again with the others. Adding workers to this queue adds no throughput, only waiting.

## FOR UPDATE SKIP LOCKED: once each, all workers busy

With the query at the top of this page:

```
400 executions of 400 jobs, 0.40 s
jobs per worker: 50 each
```

`SKIP LOCKED` makes the query skip rows that another transaction has locked, instead of waiting for them. Each worker takes the next free row, nobody waits, and the eight workers really run in parallel.

The speed-up is eight times because there were eight workers, the jobs did no database work, and commits did not wait for the disk. With durable commits it was 4 to 8 times, depending on the run. With real jobs, it grows with the number of workers only while the jobs are independent of each other and the database keeps up.

## The worker in C#

This is the loop from the test, without its counters. `db` is an `NpgsqlDataSource`:

```csharp
while (true)
{
    await using var conn = await db.OpenConnectionAsync();
    await using var tx = await conn.BeginTransactionAsync();

    await using var pick = new NpgsqlCommand(
        "select id from jobs where not done order by id limit 1 for update skip locked", conn, tx);
    var id = await pick.ExecuteScalarAsync();
    if (id is null) return;          // the test stops here; a real worker waits and asks again

    await Task.Delay(Work);          // the job itself; its database changes must use conn and tx

    await using var mark = new NpgsqlCommand("update jobs set done = true where id = @id", conn, tx);
    mark.Parameters.AddWithValue("id", id);
    await mark.ExecuteNonQueryAsync();
    await tx.CommitAsync();
}
```

**Save the job's own changes through `conn` and `tx`.** A `DbContext` with its own connection commits separately: if the claim is then rolled back, that save stays, and the next run saves it again.

If the job throws, the transaction is rolled back and the job is free again. The exception also ends this loop, so a real worker catches it, logs it, waits a moment and goes on. It also checks the service's stopping token before each job. This loop does not, so a shutdown can end it in the middle of a job, and that job then runs again.

Use this for short jobs. For long ones, [claim with a lease](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html#lease).

## Things to know before using it

### "Once" means once per committed claim

Each job here committed exactly once in a run without failures. If a job calls an external API and the transaction then fails, the job runs again, so external effects still need an idempotency key.

A job that always fails is also first in line again after every rollback, and enough of those keep every worker busy. Count attempts, and set such a job aside. Save the count after the rollback: inside the job's transaction it is rolled back too, and never reaches the limit. With several workers a job can still run a few times more than the limit, because another worker can take it before the count is saved. A job that kills the whole process is never counted this way: for that, use [a lease](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html#lease) and count in the claim.

### The lock lasts as long as the transaction

If a job takes minutes, the worker holds a connection and an open transaction for minutes (see [connection pool exhaustion](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html)). What happens to the lock when a worker is gone:

- **The worker process crashes:** the operating system closes its socket. PostgreSQL then rolls the transaction back at once, and the job is free again. If a query was still running, that can wait until the query ends.
- **The machine disappears or the network is cut:** the server may not notice for a long time. On Linux, TCP keepalive by default starts checking only after 2 hours.

Two settings on the server help:

- **Keepalive:** set `tcp_keepalives_idle`, `tcp_keepalives_interval` and `tcp_keepalives_count`. Set `tcp_user_timeout` too, for a machine that vanishes while a statement runs: [keepalive does not cover that](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html#silent). Alone it is not enough: it limits how long sent data may stay unanswered, and an idle session sends nothing. Client-side keepalive does not help the server notice a client that has vanished.
- **`idle_in_transaction_session_timeout`** ends sessions that sit idle inside an open transaction. With the work inside the transaction, a worker's session is idle in transaction for the whole job, so a value that is too short kills healthy workers and the job runs again. Set it longer than your longest job, and longer than any other transaction that waits for something outside the database, such as an outbox relay publishing a batch. To limit it to the workers, set it on their database role, and restart them: [open connections do not get it](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html#fence).

An outbox relay that hits this timeout notices only after publishing: its next command fails with SQLSTATE 25P03, which Npgsql does not mark as transient. The rows stay marked as unpublished, so the next pass should send them again. I tested the error on Npgsql 10.0.2 with a wait in place of the publish, not the second pass.

### For long jobs, claim with a lease and commit before doing the work

The claim itself must still use SKIP LOCKED:

```sql
update jobs set locked_until = now() + interval '5 minutes'
where id = (select id from jobs
            where not done and (locked_until is null or locked_until < now())
            order by id limit 1
            for update skip locked)
returning id, locked_until;

-- when the job is done; 0 rows: another worker has taken it over
update jobs set done = true where id = @id and locked_until = @lockedUntil;
```

Two common versions of this query go wrong:

- Without `for update skip locked` in the subquery, two workers can pick the same id and both claim it.
- Repeating the condition in the outer `where` instead leaves the second worker with zero rows. A loop like the one above would read that as "queue empty" and stop.

**Make the lease longer than your longest job, or renew it while working.** A slow worker whose lease runs out sees its job taken over and run twice, and if every run outlasts the lease, the job can repeat forever (with 1.5 seconds of work on a 1-second lease and two workers, it ran 12 times in 12 seconds).

Finish in the same transaction as the job's own changes, require that `locked_until` is still the value you set, and roll back on zero rows:

```csharp
// lockedUntil is the value the claim returned
await using var tx = await conn.BeginTransactionAsync();
await SaveResult(conn, tx, jobId);          // the job's own changes

await using var finish = new NpgsqlCommand(
    "update jobs set done = true where id = $1 and locked_until = $2", conn, tx)
{
    Parameters = { new() { Value = jobId }, new() { Value = lockedUntil } }
};
if (await finish.ExecuteNonQueryAsync() == 0)
{
    await tx.RollbackAsync();               // another worker has the job: save nothing
    return;                                 // in a loop, use continue
}
await tx.CommitAsync();
```

I tested this with a job that a second worker had taken over. With this finish the job's changes were saved once, in 9 of 9 runs. With `where id = @id` alone, or with zero rows ignored, they were saved twice. If you renew, use the same condition and keep the new `locked_until` for the finish. Effects outside the database can still happen twice.

### Order is only roughly kept

Workers start jobs in roughly id order, and one slow job does not hold up the ones after it. If jobs for the same entity must run in order, the queue needs a key and a rule for it, as [partitions in Kafka](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html) provide.

A polling [outbox relay](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) uses the same clause, so two relays never publish the same row at the same time. They can still publish one order's messages out of order, so run one relay at a time. The outbox has one more ordering concern, covered in [sequence ids and commit order](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).

### Index and vacuum

The test table had only its primary key. A real queue table usually wants a partial index that matches the claim, such as `create index on jobs (id) where not done`. On a large table in use, write `create index concurrently`: without it, nobody can add or finish a job [until the index is built](https://www.postgresql.org/docs/17/sql-createindex.html#SQL-CREATEINDEX-CONCURRENTLY). It cannot run inside a transaction, and a build that fails leaves an invalid index: drop that one before you try again.

Every finished job, and with leases every claim too, updates a row and leaves a dead copy behind, so autovacuum has to keep up on a busy queue table. Delete or archive finished jobs.

## Checklist

- [ ]  Every query that claims work from a table uses `FOR UPDATE SKIP LOCKED`, either directly or inside a claiming update.
- [ ]  A worker that claims nothing waits and asks again. It does not stop: the jobs left may be locked by workers that fail.
- [ ]  Long jobs do not hold the claiming transaction open. They use a lease with a timeout, and they are idempotent.
- [ ]  Dead connections and sessions left idle inside a transaction are detected (keepalive, `idle_in_transaction_session_timeout` longer than the longest job or outbox relay batch).
- [ ]  The claim query has a matching index, and finished jobs are cleaned up.

All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Correction, 23 December 2026: the advice to set `idle_in_transaction_session_timeout` lacked its condition. It must be longer than the longest job, or it ends healthy workers mid-job. Two more points were wrong: `tcp_user_timeout` was given as a replacement for the keepalive settings, and SKIP LOCKED was said to let an outbox relay run safely on several instances.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
