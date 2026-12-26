# EF Core with SERIALIZABLE on PostgreSQL: 40001 instead of lost updates, and retries that work only if they repeat the read

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-18
- Updated: 2026-12-25
- Tested: Measured with a PostgreSQL Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html
- Summary: Retrying the whole transaction gave the right total for 20 concurrent handlers. Retrying only the write lost 19 updates, even at SERIALIZABLE.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 18 December 2026 · Measured with [a PostgreSQL Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/EfSerializationRetryTests.cs)

Twenty message handlers reserve stock on the same product at the same moment. Each one loads the row, subtracts one and saves. In the [lost updates post](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html) that lost 19 of the 20 reservations, with no error anywhere. Does a stricter isolation level, `REPEATABLE READ` or `SERIALIZABLE`, with `EnableRetryOnFailure` fix it?

**Yes, but only if the retry repeats the read.** From a starting quantity of 100:

- **[The isolation level alone](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html#levels):** nothing was lost, but 19 of 20 handlers failed with SQLSTATE `40001`.
- **[The whole unit retried](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html#whole-unit)** (begin, read, decide, write, commit): all 20 succeeded and the quantity was 80. It took 38 to 43 retries and about 4 seconds, almost all of it waiting. **On a slower network it was much worse:** with 5 ms added in each direction, the last of 20 handlers needed almost a minute, and 11 to 15 of 50 failed.
- **[Only the write retried](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html#trap):** all 20 reported success, and 19 reservations were lost, even at serializable.

For a plain counter, stock or balance, [an atomic `UPDATE`](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html#what-to-do) is simpler and had no conflicts at all.

I measured this with Npgsql.EntityFrameworkCore.PostgreSQL 10.0.1 (Npgsql 10.0.2, EF Core 10.0.4) on the `postgres:17-alpine` image in Testcontainers; the test in the repository now uses 10.0.4. [The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/EfSerializationRetryTests.cs) has seven cases in four methods, and the final version passed twice in a row. The numbers below are from those two runs. PostgreSQL ran with the Testcontainers defaults, which turn off `fsync`, `full_page_writes` and `synchronous_commit`, so commits did not wait for the disk. Figures with durable commits are from separate runs with all three settings on; the linked test does not turn them on.

## The results

| Case (20 handlers, 1 row) | Outcome | Final quantity | Time |
|---|---|---|---|
| Read committed, no retry | 20 committed, 0 errors | 99 (**19 lost**) | 0.19 / 0.19 s |
| Repeatable read, no retry | 1 committed, **19 failed with 40001** | 99 (0 lost) | 0.02 / 0.02 s |
| Serializable, no retry | 1 committed, **19 failed with 40001** | 99 (0 lost) | 0.07 / 0.06 s |
| Repeatable read, whole unit in `strategy.ExecuteAsync` | 20 of 20 succeeded, 41 / 38 retries, at most 4 attempts | **80** | 4.21 / 4.33 s |
| Serializable, whole unit in `strategy.ExecuteAsync` | 20 of 20 succeeded, 43 / 40 retries, at most 4 attempts | **80** | 4.37 / 4.22 s |
| Serializable, only the write in `strategy.ExecuteAsync` | 20 of 20 succeeded, 40 / 41 retries | 99 (**19 lost**) | 4.39 / 4.33 s |

Two numbers per cell are the two runs. The deadlock case is [further down](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html#deadlock).

## The setup: all twenty read before anyone writes

One stock row with quantity 100. Twenty handlers each run, in a new `DbContext`:

```
await using var tx = await db.Database.BeginTransactionAsync(isolation);
var stock = await db.Stock.SingleAsync(s => s.Id == id);
await barrier.SignalAndWait();   // all 20 have read before any of them writes
stock.Quantity -= 1;
await db.SaveChangesAsync();
await tx.CommitAsync();
```

An async barrier holds every handler after its read until all twenty have read. That forces a full overlap. In the retry cases each handler waits at the barrier only the first time it gets there; retries run freely. The barrier gives up after 30 seconds, so a stuck handler fails the test instead of hanging it.

The test counts commits, exceptions (with the whole exception chain, the SQLSTATE and the step that raised it), attempts per handler, the final quantity and the time.

## 1. Read committed loses updates; the stricter levels refuse them

At read committed, the explicit transaction changed nothing compared with the lost updates post. All twenty committed, and the quantity went from 100 to 99. Each `UPDATE` waited for the row lock, then wrote its own 99.

At repeatable read and at serializable, exactly one handler committed. The other nineteen failed in `SaveChanges`, on the `UPDATE`, not on the commit:

```
Error x19: at SaveChanges: InvalidOperationException <- DbUpdateException <- PostgresException
  40001 'could not serialize access due to concurrent update' IsTransient=True
Outer message: An exception has been raised that is likely due to a transient failure.
```

Nothing was lost: one commit, one unit off the stock. Isolation turned a silent bug into a loud one. That is better, but on its own it is not a fix.

### The number 19 is set by the test

Every handler read before the first write, so everyone but the winner was working from an old snapshot. The 19 lost updates at read committed come from the same setup. In real traffic a handler fails when its transaction overlaps another writer on the same row. Two overlapping handlers are enough for one of them to fail.

### In provider 10, `catch (DbUpdateException)` does not catch it

Without `EnableRetryOnFailure`, version 10 of the provider uses its default `NpgsqlExecutionStrategy`. It wraps a transient error from a query or `SaveChanges` in an `InvalidOperationException` with the message above ([NpgsqlExecutionStrategy.cs, v10.0.1](https://github.com/npgsql/efcore.pg/blob/v10.0.1/src/EFCore.PG/Storage/Internal/NpgsqlExecutionStrategy.cs)). To find the 40001, walk the inner exceptions down to the `PostgresException`.

Version 11 changed this ([release notes](https://www.npgsql.org/efcore/release-notes/11.0.html); tested on 11.0.0): the wrapper is gone, and a 40001 or 40P01 during `SaveChanges` arrives as a `DbUpdateConcurrencyException` with the `PostgresException` inside. A 40001 from your own `CommitAsync` is a plain `PostgresException` in both versions. Checking the SQLSTATE works in all these cases.

So in version 11, a `catch (DbUpdateConcurrencyException)` that you wrote for a version token also catches these errors from `SaveChanges`. Reloading the entity in the same transaction is not enough for a 40001: roll back and start again from the first read. By the source, `EnableRetryOnFailure` still retries them, because it [looks at the inner exception](https://github.com/dotnet/efcore/blob/v11.0.0/src/EFCore/Storage/ExecutionStrategy.cs#L486-L500).

### Serializable reported the same error here

In the serializable runs, the message was also "concurrent update". All twenty handlers wrote the same row, so PostgreSQL caught the conflict at the `UPDATE`. The other serializable error, "read/write dependencies among transactions", typically at commit, never appeared. That one is for transactions that read data the others change or add to, without updating the same row. In this test they all update the same row.

### Repeatable read or serializable?

If the handler only decides on the row it updates, as here, repeatable read is enough. If the decision depends on rows it reads but does not update, such as "at most ten open orders per customer", use serializable. Two handlers can both count nine and both add one. Neither updates a row the other updates, so repeatable read lets both commit. The [PostgreSQL docs](https://www.postgresql.org/docs/17/transaction-iso.html) say that such rules are "not likely to work correctly" at repeatable read without explicit locks. At serializable, one of the two fails with 40001, and the retry counts again.

In a separate test with EF Core, both handlers committed at repeatable read, and the customer had 11 open orders. At serializable with `EnableRetryOnFailure()`, one attempt failed with 40001, the retry counted ten and refused, and the customer had 10. All handlers that touch the rule have to run at serializable.

## 2. With the retrying strategy, an explicit transaction is refused at the first query

With `EnableRetryOnFailure()` on, I began a transaction and ran the same handler code. `BeginTransactionAsync` worked. The first query, `SingleAsync`, threw:

```
InvalidOperationException: The configured execution strategy 'NpgsqlRetryingExecutionStrategy' does not
support user-initiated transactions. Use the execution strategy returned by
'DbContext.Database.CreateExecutionStrategy()' to execute all the operations in the transaction as a
retriable unit.
```

The [outbox retry post](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html) showed this on `SaveChanges`. Queries go through the execution strategy too (EF Core's `SingleQueryingEnumerable` calls `ExecutionStrategy.ExecuteAsync`), so the read is where it fails first. The check is in `OnFirstExecution`: a retrying strategy throws if the context already has a transaction. So any explicit transaction without `CreateExecutionStrategy()` fails on its first query or save.

## 3. Retrying the whole unit: correct, 38 to 43 retries, about 4 seconds

Simplified from the test, plus a check on processed messages that the test does not have. It stops a second subtraction when the connection is lost during the commit and the strategy runs a unit again that was already saved:

```
await using var outer = new StockDb(cs, retry: true);
var strategy = outer.Database.CreateExecutionStrategy();
await strategy.ExecuteAsync(async () =>
{
    await using var db = new StockDb(cs, retry: true);       // a new context per attempt
    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
    if (await db.Processed.AnyAsync(p => p.MessageId == messageId)) return; // an earlier attempt or delivery committed
    db.Processed.Add(new ProcessedMessage { MessageId = messageId });       // saved together with the stock
    var stock = await db.Stock.SingleAsync(s => s.Id == id); // read again on every attempt
    if (stock.Quantity <= 0) throw new OutOfStockException();
    stock.Quantity -= 1;
    await db.SaveChangesAsync();
    await tx.CommitAsync();
});
```

`retry: true` turns on `EnableRetryOnFailure()` in the test's own `DbContext`. Set it in your `UseNpgsql` options: without it, this code runs only once and a 40001 is not retried.

`messageId` comes from the incoming message, and it has to be the primary key: `modelBuilder.Entity<ProcessedMessage>().HasKey(p => p.MessageId)`. If two deliveries arrive at once and one fails on that key (23505), the strategy does not retry it; the redelivery is skipped. If out of stock is a normal answer for you, save that result with the message id instead of throwing. In a service, also pass your token to the calls inside and to the strategy, as in `ExecuteAsync(async ct => { ... }, ct)`. Without it, a wait between retries (up to 30 seconds) ignores a shutdown.

Each attempt starts a new transaction, reads the current quantity, decides and writes. That is what the PostgreSQL docs ask for, and what the outbox retry post found you need: an empty change tracker on every attempt.

In the test, every handler succeeded, in both runs and at both levels, and the final quantity was 80. Every failed attempt was the same 40001 on `SaveChanges`, and the strategy retried each one.

| Run | Attempts total | First-round retries + later retries | Handlers needing 1 / 2 / 3 / 4 attempts | Last handler done |
|---|---|---|---|---|
| Repeatable read, run 1 | 61 | 19 + 22 | 1 / 2 / 12 / 5 | 4.21 s |
| Repeatable read, run 2 | 58 | 19 + 19 | 1 / 2 / 15 / 2 | 4.33 s |
| Serializable, run 1 | 63 | 19 + 24 | 1 / 1 / 12 / 6 | 4.37 s |
| Serializable, run 2 | 60 | 19 + 21 | 1 / 2 / 13 / 4 | 4.22 s |

The first 19 failures in every run are forced by the barrier, as in section 1. The rest, 19 to 24 here and 17 to 27 in 40 later runs on GitHub's machines (25 December 2026), depend on how many handlers retry at the same moment.

### Almost all of the 4 seconds was waiting

The finish times came in clusters that match [the delay formula](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html#rules). This is repeatable read, run 1:

```
Handlers finished at (s): 0.02 0.03 0.03 1.03 1.04 1.04 1.05 1.06 1.06 1.08 1.09 1.10 1.10 1.12 1.13
                          4.11 4.12 4.15 4.17 4.21
```

One handler won the first round. Nineteen retried at once (the first retry has no delay), and two of them got through. The rest waited about 1 second, and twelve succeeded then. The last five waited about 3 more seconds and finished at about 4.2 seconds, on their fourth attempt.

The database work is a small part of that. Without retries, the burst at repeatable read and serializable was over in 0.02 to 0.07 seconds. And the random factor only spreads each wave by 10 percent: the 1-second wave spread over about 0.1 seconds, so its handlers collided again with each other.

### How close it came to the limit

The worst handler used 4 of its 7 attempts. In the 40 later runs, each at both levels, a handler needed a fifth attempt in 2 of 80 cases; none gave up. With durable commits it took 40 to 48 retries, and in one of six runs a handler needed a fifth attempt and the run took 12 seconds. The next delays would have been about 7, 15 and 30 seconds. In a separate test with more handlers, some did wait those out and then failed with `RetryLimitExceededException` after about a minute: 3 of 200 handlers in one of three runs. A slower network makes it much worse. With 5 ms added in each direction, 20 handlers all succeeded but needed up to 59 seconds, and 11 to 15 of 50 failed.

### Compared with a concurrency token

The lost updates post did the same with an `xmin` token and a tight retry loop, with no delay: 84 to 86 conflicts, or 151 to 159 with durable commits. The backoff here cut that to 38 to 48, but the handlers waited for seconds. The atomic `ExecuteUpdateAsync` there had no conflicts at all.

## 4. The trap: retry only the write, and serializable loses updates too

```
var stock = await db.Stock.SingleAsync(s => s.Id == id);  // outside the transaction
await barrier.SignalAndWait();                              // all 20 have read 100
stock.Quantity -= 1;                                        // decided outside
await strategy.ExecuteAsync(async () =>
{
    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
    await db.SaveChangesAsync();
    await tx.CommitAsync();
});
```

This looks safe. The write is serializable, and transient errors are retried. All twenty handlers succeeded. Some attempts still failed with 40001 (40 and 41 in the two runs), and the strategy retried them. The final quantity was **99**: 19 reservations lost, the same as with no transaction at all. With durable commits it took 11 to 29 seconds and 42 to 57 retries, and still lost 19 updates.

The isolation level only protects what the transaction itself reads. Here it read nothing. The value 99 was decided before `BEGIN`, and every attempt sent it again. A 40001 did not help: the retry wrote the same stale 99, just later.

The same goes for catching the 40001 outside and moving on. In section 1, nineteen handlers threw. If the caller logs that and acks the message, nineteen reservations are gone. If it rethrows and the broker redelivers, the handler runs again from the top. That is a retry of the whole unit too, one level up.

## 5. A deadlock: 1 second to detect, then retried at once

Two transfers between the same two accounts, in opposite order, at read committed. Each runs inside `strategy.ExecuteAsync` with a new context per attempt. A barrier, on each transfer's first arrival only, makes each one lock its first row before it updates the second:

```
Deadlock: 5 rounds x 2 transfers, attempts 15, failed attempts 5, gave up 0, balances 1000 + 1000 = 2000, deadlock_timeout 1s
Round times (s): 1.02 1.01 1.00 1.00 1.00
Failed attempt x5: at second UPDATE: PostgresException 40P01 'deadlock detected' IsTransient=True
```

Five deadlocks in five rounds, one victim each, and the same in both runs. The victim failed on its second `UPDATE`. The strategy retried it at once, and both transfers went through. The balances came out right. Here the 40P01 came straight from `ExecuteUpdateAsync` as a `PostgresException`, without the `DbUpdateException` wrapper.

Each round took 1.00 to 1.02 seconds. That is PostgreSQL's `deadlock_timeout`, default `1s`, "the amount of time to wait on a lock before checking to see if there is a deadlock condition" ([lock management settings](https://www.postgresql.org/docs/17/runtime-config-locks.html)). So retrying a deadlock works, but each one costs a full second of a blocked handler first. Updating the two rows in id order avoided it: no deadlock in 15 rounds, against 15 in 15 without the order, in a separate test.

## What to do

- **For a counter, stock or balance, use an atomic update first.** `ExecuteUpdateAsync` with the rule in the `WHERE` clause had zero conflicts in the [lost updates post](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html), at read committed. Under repeatable read or serializable the same statement fails with 40001 too: in a separate test 18 or 19 of 20 simultaneous updates did, in all six runs. With the whole unit retried all twenty succeeded, after 59 to 73 attempts and 4 to 12 seconds.

- **If you use repeatable read or serializable, retry the whole unit.** Begin, read, decide, write, commit, all inside `CreateExecutionStrategy().ExecuteAsync`, with a new `DbContext` (or an empty change tracker) per attempt. That gave 80 every time.

- **Do it in every handler that writes the row.** One that still reads and saves at read committed can read the old value, wait, and then overwrite what the others saved, without an error. In a separate test that lost an update in 9 of 9 runs, whether the other handler used repeatable read, serializable or `for update`.

- **Never read before the retried block.** A value decided outside the transaction is written again on every retry. Serializable plus retries still lost 19 of 20.

- **Save the message id in the same transaction.** If the connection drops during the commit, or the message is redelivered, a unit that already committed runs again and the stock goes down twice ([how to prevent that](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html)). That goes for the atomic update too, and there you also have to check the row count, because an update that matches no row is not an error. This sample is compiled, not run; the same steps ran in [the lost updates test](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html#twice):

  ```
  await strategy.ExecuteAsync(async () =>
  {
      await using var db = new StockDb(cs, retry: true);
      await using var tx = await db.Database.BeginTransactionAsync();
      if (await db.Database.ExecuteSqlAsync(
          $"insert into processed_messages (message_id) values ({messageId}) on conflict do nothing") == 0) return;
      if (await db.Stock.Where(s => s.Id == id && s.Quantity > 0)
          .ExecuteUpdateAsync(u => u.SetProperty(s => s.Quantity, s => s.Quantity - 1)) == 0)
          throw new OutOfStockException();
      await tx.CommitAsync();
  });
  ```

- **Expect the default delays.** 0, 1, 3, 7, 15, 30 seconds. Under contention, handlers wait seconds, not milliseconds. If that is too slow for a hot row, pass a shorter `maxRetryDelay` **and** a higher `maxRetryCount`. In a separate test, `EnableRetryOnFailure(maxRetryCount: 30, maxRetryDelay: TimeSpan.FromMilliseconds(500), errorCodesToAdd: null)` got all 20 handlers through in 8 to 9 seconds. With the same delay and the default 6 retries, 11 or 12 of 20 failed. Use it only on the `DbContext` of the handlers that need it: the same setting covers lost connections, and by [the formula](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html#rules) it waits about 15 seconds in total instead of about a minute, so it can give up during a failover.

- **Without `EnableRetryOnFailure`, catch by SQLSTATE, not by type.** In provider 10 the 40001 arrived as `InvalidOperationException` → `DbUpdateException` → `PostgresException`. Walk the chain and check `SqlState` or `IsTransient`.

- **Keep side effects out of the retried block.** It ran up to 4 times per handler here. An HTTP call or a broker publish inside it runs that often too. Use an [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html).

- **Lock rows in a fixed order.** A retried deadlock still cost one second each time.

- **Give a failure after the last retry somewhere to go.** `RetryLimitExceededException` did not happen with 20 handlers and the default settings, but it did with 50 on a slower network. Look at the error inside it. If that is a 40001 or 40P01, too many handlers wanted the same rows, and the message itself is fine. Let it be delivered again later, after a longer wait and only a few times, and only then send it to the dead letters. Do not put a second retry loop directly around this one: 7 attempts here times the consumer's own retries multiply. If it is a lost connection or a timeout, the database may be down: [check that, and wait instead](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#give-up), or an outage sends healthy messages to the dead letters.

## The rules behind the results, from the docs and the source

### PostgreSQL

- **Read committed:** a second `UPDATE` waits for the first writer, and if it commits, "the second updater proceeds with its operation using the updated version of the row" ([PostgreSQL 17, transaction isolation](https://www.postgresql.org/docs/17/transaction-iso.html)). EF Core's `UPDATE` sets the value it calculated, so that does not save you.
- **Repeatable read:** if the first updater commits, the transaction "will be rolled back with the message `ERROR: could not serialize access due to concurrent update`", and the application "should abort the current transaction and retry the whole transaction from the beginning" (same page). At this level a transaction that only reads never fails this way.
- **What to retry:** serialization failures "will always have the SQLSTATE code `40001`". "It may also be advisable to retry deadlock failures", SQLSTATE `40P01`. And: "It is important to retry the complete transaction, including all logic that decides which SQL to issue and/or which values to use." PostgreSQL itself "does not offer an automatic retry facility" ([13.5, Serialization Failure Handling](https://www.postgresql.org/docs/17/mvcc-serialization-failure-handling.html)).

### Npgsql and EF Core

- **Npgsql marks both as transient.** `PostgresException.IsTransient` returns true for `SerializationFailure` and `DeadlockDetected`, among others ([PostgresException.cs, v10.0.2](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/PostgresException.cs)). The [Npgsql transient errors post](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html) tested that for one deadlock and one write skew. The test here printed `IsTransient=True` on every 40001 and 40P01 it caught.
- **EF Core's provider retries on exactly that:** `(ex as NpgsqlException)?.IsTransient == true || ex is TimeoutException` ([NpgsqlTransientExceptionDetector.cs, v10.0.1](https://github.com/npgsql/efcore.pg/blob/v10.0.1/src/EFCore.PG/Storage/Internal/NpgsqlTransientExceptionDetector.cs)). Before it decides, the strategy unwraps a `DbUpdateException` to its inner exception (`CallOnWrappedException` in [ExecutionStrategy.cs, v10.0.4](https://github.com/dotnet/efcore/blob/v10.0.4/src/EFCore/Storage/ExecutionStrategy.cs)).
- **The defaults of `EnableRetryOnFailure()`:** `DefaultMaxRetryCount = 6` and `DefaultMaxDelay = 30` seconds (same file). The test read them from the strategy it got: `MaxRetryCount 6, MaxRetryDelay 30 s`.
- **The delay** before retry n (counting from 0) is `2^n - 1` seconds, times a random factor between 1 and 1.1, capped at 30 s (`GetNextDelay`, same file). So the delays are 0, about 1, 3, 7 and 15 seconds, then 30. The first retry has no delay at all. Six retries, seven attempts, about 56 to 59 seconds of waiting in the worst case.

## What this test does not cover

- More than one hot row. More than twenty handlers ran only in the separate tests described above. The numbers in the tables come from two runs of the final test, against one PostgreSQL 17 container on the same machine.
- Normal overlap. The barrier forces the worst case: every handler reads before any writes. With less overlap there would be fewer failures and retries; how many fewer depends on your traffic.
- Serializable failures from read/write dependencies (write skew): all 40001 failures in the linked test were write-write conflicts on the `UPDATE`. The separate test under "Repeatable read or serializable?" ran one write skew case with EF Core, and the [Npgsql transient errors post](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html) has one with plain Npgsql.
- Reaching `RetryLimitExceededException`, and a custom `maxRetryCount` or `maxRetryDelay`. Both ran only in the separate tests described above.
- A failed commit whose outcome is unknown. That is a different problem, covered in the [frozen PostgreSQL post](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html).
- `SELECT ... FOR UPDATE`, which makes handlers wait instead of fail. I measured it separately, in the [lost updates post](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html).
- One strategy instance shared by concurrent handlers. The strategy keeps its list of exceptions in the instance, so the test made one per handler. I did not test sharing one.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
