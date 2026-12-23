# PostgreSQL as a job queue in .NET: FOR UPDATE SKIP LOCKED, measured

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Tested: Tested with Npgsql 10 on PostgreSQL 17 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html
- Summary: Eight .NET workers claiming 400 short jobs from one PostgreSQL table: a naive select-then-update ran nearly every job 8 times; FOR UPDATE ran each once but one at a time, and 3 of 8 workers never got a job; FOR UPDATE SKIP LOCKED ran each once with every worker busy, 8 times faster. Tested on PostgreSQL 17.

Duong Quang Hung · 17 December 2026 · Tested with Npgsql 10 on PostgreSQL 17 (Testcontainers) · [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/PostgresQueueTests.cs)

A table with a `done` flag and a few background workers is often the simplest job queue a .NET service can have. It needs no extra infrastructure, and jobs are written in the same transaction as the data they belong to. Whether it works depends on one clause in the query that claims the next job. I measured three ways of claiming with Npgsql on real PostgreSQL 17, in [one test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/PostgresQueueTests.cs) with three variants.

## The setup

There is a table of 400 jobs and eight workers. Each worker loops:

1. Open a transaction.
2. Select the next unfinished job.
3. Do the job.
4. Mark it done and commit.
5. Stop when the select returns nothing.

The work happens inside the transaction, which is what keeps a claimed job locked while it runs. Here the "job" is a 5 ms `Task.Delay`, so it costs the database nothing. The only difference between the variants is the select.

The test also counts how many jobs each worker ran. It checks that no worker stopped while jobs were still pending, and in no run did one.

One thing matters for the timing: all eight connections are opened once before the clock starts. In my first two runs they were not. Opening a connection from cold in this Docker environment can take over a second, so one worker sometimes had the queue to itself for a while. In one of those runs the naive variant produced no duplicates at all, and in another the fast variant was as slow as the others. The duplicates below depend on workers actually overlapping. A test that does not make them overlap can pass against a broken queue.

The numbers below come from the runs with warm connections, six in all. Their results were close to identical every time.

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

A plain `select` takes no lock, so nothing stops the other workers from reading a row while one worker is busy with it. A worker cannot run the same job twice, because after it commits, its own next select no longer sees that job. So no job can run more than eight times. The maximum is 3,200 executions, and the runs got within 4 to 22 of it. Each worker ran almost all 400 jobs, so nearly every job ran eight times. In a real system that would be eight emails, eight charges or eight shipments.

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

The run took 3.20 s, eight times longer than the next variant. With eight workers kept busy that equals the jobs running one after another, at about 8 ms each (the 5 ms job plus the database round trips). I worked that 8 ms out from the SKIP LOCKED run; I did not time a single worker separately.

The per-worker counts show something else. In all three runs where I counted, three of the eight workers never got a single job. Waiting for a row lock is not a fair queue: a worker that wakes up and moves on to the next row competes for it again with the others. Adding workers to this queue adds no throughput, only waiting.

## FOR UPDATE SKIP LOCKED: once each, all workers busy

```sql
select id from jobs where not done order by id limit 1 for update skip locked;
```

```
400 executions of 400 jobs, 0.40 s
jobs per worker: 50 each
```

`SKIP LOCKED` makes the query skip rows that another transaction has locked, instead of waiting for them. Each worker takes the next free row, nobody waits, and the eight workers really run in parallel. Each ran exactly 50 jobs, and the whole queue took 0.40 seconds.

The speed-up is eight times because there were eight workers and the jobs did no database work. With real jobs, it grows with the number of workers only while the jobs are independent of each other and the database keeps up.

## Things to know before using it

- **The lock lasts as long as the transaction.** If a job takes minutes, the worker holds a connection and an open transaction for minutes (see [connection pool exhaustion](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html)).
  - If the worker process crashes, the operating system closes its socket. PostgreSQL then rolls the transaction back at once, and the job is free again.
  - If the machine disappears or the network is cut, the server may not notice for a long time. On Linux, TCP keepalive by default starts checking only after 2 hours.
  - Set `tcp_keepalives_idle`, `tcp_keepalives_interval` and `tcp_keepalives_count` (or `tcp_user_timeout`) on the server. Client-side keepalive does not help the server notice a client that has vanished.
  - Set `idle_in_transaction_session_timeout` to end sessions that sit idle inside an open transaction, and set it longer than your longest job. With the work inside the transaction, a worker's session is idle in transaction for the whole job, so a shorter value kills healthy workers and the job runs again.

- **For long jobs, claim with a lease and commit before doing the work.** In that case the claim itself must still use SKIP LOCKED:

  ```sql
  update jobs set locked_until = now() + interval '5 minutes'
  where id = (select id from jobs
              where not done and (locked_until is null or locked_until < now())
              order by id limit 1
              for update skip locked)
  returning id;
  ```

  Two common versions of this query are unsafe.

  - Without `for update skip locked` in the subquery, two workers can pick the same id and both claim it.
  - Repeating the condition in the outer `where` leaves the second worker with zero rows. A loop like the one above would read that as "queue empty" and stop.

  A lease also means a slow worker whose lease runs out can see its job taken over and run twice. I did not test this variant here.

- **Order is only roughly kept.** With SKIP LOCKED, workers start jobs in roughly id order, and one slow job does not hold up the ones after it. If jobs for the same entity must run in order, the queue needs a key and a rule for it, as [partitions in Kafka](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html) provide.

- **Index and vacuum.** The test table had only its primary key. A real queue table usually wants a partial index that matches the claim, such as `create index on jobs (id) where not done`.

  - Every finished job, and with leases every claim too, updates a row and leaves a dead copy behind, so autovacuum has to keep up on a busy queue table.
  - Delete or archive finished jobs.

- **"Once" means once per committed claim.** Each job here committed exactly once in a run without failures. If a job calls an external API and the transaction then fails, the job runs again, so external effects still need an idempotency key.

The same clause is what lets a polling [outbox relay](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) run safely on several instances. The outbox has an extra ordering concern, covered in [sequence ids and commit order](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).

## Checklist

- [ ]  Every query that claims work from a table uses `FOR UPDATE SKIP LOCKED`, either directly or inside a claiming update.
- [ ]  A claim that returns nothing is treated as "queue empty" only if the claim skips locked rows.
- [ ]  Long jobs do not hold the claiming transaction open. They use a lease with a timeout, and they are idempotent.
- [ ]  Dead connections and sessions left idle inside a transaction are detected (keepalive, `idle_in_transaction_session_timeout` longer than the longest job).
- [ ]  The claim query has a matching index, and finished jobs are cleaned up.

All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

The same SKIP LOCKED queue inside a library: [when a Hangfire job runs twice on PostgreSQL, measured](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Correction, 23 December 2026: the advice to set `idle_in_transaction_session_timeout` lacked its condition. It must be longer than the longest job, or it ends healthy workers mid-job.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
