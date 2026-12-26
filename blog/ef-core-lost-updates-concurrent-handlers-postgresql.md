# Lost updates in parallel .NET message handlers: measured with EF Core on PostgreSQL

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-25
- Tested: Tested with EF Core 10 and Npgsql.EntityFrameworkCore.PostgreSQL 10.0.1 and 10.0.4 on PostgreSQL 17 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html
- Summary: Without a concurrency token, 19 of 20 concurrent stock updates vanished with no error. One atomic ExecuteUpdateAsync gave the right total, no retries.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Tested with EF Core 10 and Npgsql.EntityFrameworkCore.PostgreSQL 10.0.1 and 10.0.4 on PostgreSQL 17 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/LostUpdateTests.cs)

A burst of `OrderPlaced` messages is handled in parallel, and each handler reserves stock for the same product with the usual EF Core code: load the row, subtract, `SaveChangesAsync`. Every handler succeeds, nothing is logged, and the stock count is wrong. How wrong, and what do the fixes cost? I let twenty handlers each take one unit from a stock of 100, so the right answer is 80:

- **[No concurrency token](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html#none):** the stock ends at 99. 19 of 20 reservations are lost, without an error.
- **[An `xmin` token with retries](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html#xmin):** 80, at the price of 84 and 86 conflicts in two runs, and 151 to 159 with durable commits. With a short random wait before each retry it was 29 to 35.
- **[One atomic `ExecuteUpdateAsync`](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html#atomic):** 80, with no conflicts and no retries. Use this for stock, counters and balances.

Measured with EF Core 10 and Npgsql against real PostgreSQL 17, in [three tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/LostUpdateTests.cs). An async barrier makes all twenty handlers overlap, so it is guaranteed rather than left to timing. Real traffic overlaps less neatly, but it only takes two handlers. The concept, and how it applies to event sourcing, is in [optimistic concurrency in event sourcing](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html).

## Without a concurrency token: 19 of 20 reservations disappear

```csharp
var stock = await db.Stock.SingleAsync(s => s.Id == id);
stock.Quantity -= 1;
await db.SaveChangesAsync();
```

All twenty handlers read 100, all twenty write 99, and all twenty `SaveChangesAsync` calls succeed. The final quantity is **99 instead of 80**, with no exception anywhere. EF Core's `UPDATE` sets the new value it calculated; it has no way to know the value it read is stale. Same result in both runs.

## With xmin as concurrency token: correct, but 84 and 86 conflicts for 20 updates

```csharp
public class Stock
{
    public int Id { get; set; }
    public int Quantity { get; set; }

    [Timestamp]
    public uint Version { get; set; } // mapped to PostgreSQL's xmin system column
}
```

With a `uint` marked `[Timestamp]` (or `IsRowVersion()` in the model), Npgsql [maps it to PostgreSQL's `xmin`](https://www.npgsql.org/efcore/modeling/concurrency.html). That is a system column holding the id of the transaction that wrote the current row version, so it changes with every committed update and no extra column is needed. EF Core adds the version it read to the `WHERE` clause, and when no row matches, `SaveChangesAsync` throws `DbUpdateConcurrencyException`. Each handler catches it, loads the row again with a new `DbContext`, and retries.

The final quantity is **80**, every reservation applied. But it took **84 and 86 conflicts** (two runs) to apply 20 updates, and 151 to 159 in three separate runs on a server with durable commits, which the linked test does not use. Each conflict costs a failed `UPDATE` plus a new `SELECT`.

The linked test uses the Testcontainers defaults, which turn off `fsync`, `full_page_writes` and `synchronous_commit`, so commits did not wait for the disk. A slower commit gives the other handlers more time to read a version that is about to change.

### More handlers on one row, many more conflicts

The test makes this burst on purpose: the barrier forces the first round to collide completely (19 conflicts), and the later retries run unsynchronised, so how often they collide again depends on timing. With more handlers on one row, conflicts grow faster than the number of handlers. The loop below, which waits between attempts, had 29 to 35 conflicts with 20 handlers, 119 to 133 with 50, and 371 to 388 with 100.

### Retry the read and the decision, with a limit

Rerunning only `SaveChangesAsync` with the same entity fails again, because it still carries the version it read. The retry also needs a limit, so a handler under heavy contention eventually gives up and lets the message go to [the retry and dead-letter path](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html). (The test's retry loop has no limit, for brevity.)

The loop with a limit and a random wait:

```csharp
for (var attempt = 1; ; attempt++)
{
    await using var db = await factory.CreateDbContextAsync(ct);   // a new context reads the row again
    var stock = await db.Stock.SingleAsync(s => s.Id == id, ct);
    if (stock.Quantity == 0)
        return ReservationResult.OutOfStock;                       // decide again, on the new value
    stock.Quantity -= 1;
    try
    {
        await db.SaveChangesAsync(ct);
        return ReservationResult.Reserved;
    }
    catch (DbUpdateConcurrencyException) when (attempt < 10)
    {
        await Task.Delay(Random.Shared.Next(10, 50) * attempt, ct);
    }
}
```

Keep the random wait. With it, all 20 handlers succeeded in 3 of 3 runs with durable commits, in at most 4 attempts each. Without it, 5 to 7 of the 20 reached the limit.

A limit of 10 is not always enough: with 50 handlers and a slower network (5 ms added in each direction), up to 3 of 50 reached it. They threw `DbUpdateConcurrencyException` and changed nothing, so the message can be delivered again.

### If a person edits the row, do not retry

This loop is for a handler that can decide again by itself. When a user saves a form, a retry would write their values over a change they never saw. Send `Version` along with the form, and put it back before you save, [as Microsoft's tutorial does](https://learn.microsoft.com/en-us/aspnet/core/data/ef-rp/concurrency):

```csharp
db.Entry(stock).Property(s => s.Version).OriginalValue = request.Version;
```

On `DbUpdateConcurrencyException`, show the user the current values, or return a 409 from an API.

From version 11 of Npgsql's EF Core provider, a deadlock (40P01) or a serialization failure (40001) during `SaveChanges` throws this exception too, with the `PostgresException` inside ([release notes](https://www.npgsql.org/efcore/release-notes/11.0.html); [tested on 11.0.0](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html#levels); the rest of this page used version 10). After a deadlock the row may not have changed at all, so check `InnerException` before you tell a user that somebody else edited it.

## With an atomic update: correct, no conflicts, no retries

```csharp
var updated = await db.Stock
    .Where(s => s.Id == id && s.Quantity > 0)          // the business rule, checked by the database
    .ExecuteUpdateAsync(u => u.SetProperty(s => s.Quantity, s => s.Quantity - 1));

if (updated == 0)
    return ReservationResult.OutOfStock; // reject the reservation
```

This sends one statement, roughly `UPDATE stock SET quantity = quantity - 1 WHERE id = @id AND quantity > 0`. Final quantity **80**, zero conflicts, zero retries, one round trip per handler. The rule "never below zero" moves into the `WHERE` clause, and the affected row count tells the handler whether it won. A count of 0 can also mean that the product does not exist. To take more than one unit, the rule is `s.Quantity >= amount`.

`ExecuteUpdateAsync` [does not check a concurrency token](https://learn.microsoft.com/en-us/ef/core/saving/execute-insert-update-delete#concurrency-control-and-rows-affected), so the rule has to be in the `WHERE` clause. It also does not change an entity you have already loaded. Do not load the same row, call `ExecuteUpdateAsync` and then `SaveChangesAsync` on one `DbContext`: the entity still has the old quantity, so if you change it, the save can overwrite the atomic update.

### Why handlers do not overwrite each other

Under PostgreSQL's default [READ COMMITTED isolation](https://www.postgresql.org/docs/17/transaction-iso.html), a concurrent `UPDATE` waits for the row lock and then re-checks the `WHERE` clause against the row as the previous writer left it. So handlers queue for a moment, and the stock rule is checked against the current value. (Under REPEATABLE READ or SERIALIZABLE the same statement raises a serialization failure instead.)

### It can still run twice

The statement commits by itself. If the same message is delivered again, or `EnableRetryOnFailure` repeats an update that [timed out but was committed](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html), one more unit disappears. The token version has the same gap, because its retry reads the row again and subtracts again. I tested the timeout case by freezing PostgreSQL as the update was sent: one message took two units, without an error, in 3 of 3 runs, with the atomic update and with the token.

So write the message id to a table in the same transaction, as an [idempotent consumer](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) does. In the same test the message then took one unit, also when the freeze hit the `COMMIT`. The code below ran in that test, without the token on its last line (tested on its own). `processed_messages` needs a unique key on `message_id`:

```csharp
await using var outer = await factory.CreateDbContextAsync(ct);
return await outer.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    await using var tx = await db.Database.BeginTransactionAsync(ct);

    var isNew = await db.Database.ExecuteSqlAsync(
        $"insert into processed_messages (message_id) values ({messageId}) on conflict do nothing", ct);
    if (isNew == 0)
        return ReservationResult.AlreadyDone;    // already reserved: continue as for Reserved

    var updated = await db.Stock
        .Where(s => s.Id == id && s.Quantity > 0)
        .ExecuteUpdateAsync(u => u.SetProperty(s => s.Quantity, s => s.Quantity - 1), ct);
    if (updated == 0)
        return ReservationResult.OutOfStock;     // id rolled back: a redelivery decides again

    await tx.CommitAsync(ct);
    return ReservationResult.Reserved;
}, ct);   // without this token, a wait between retries (up to 30 s) ignores a shutdown
```

Three cases need a change to this code:

- **More than one handler uses the table.** Add the handler's name to the key and to the insert, or the second handler skips its work.
- **One message has several products.** Insert the id once and update all products in that transaction, always in id order.
- **You publish a rejection.** Store it with the message id and commit, or a redelivery after a restock reserves stock for an order you already rejected. When the id already exists, return the stored result, because `AlreadyDone` can then also mean rejected.

### When one statement is not enough

An atomic update only works when the change can be expressed as one statement on the current values. When the decision needs the loaded entity or domain logic, the concurrency token with a retry is the right tool.

The token only guards the rows you update. If the decision also depends on rows you only read, such as the total of a customer's open orders, another handler can change those and you get no conflict. For that, use a `SERIALIZABLE` transaction in every handler that reads or changes those rows, and [retry the whole transaction](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html#whole-unit). The sample there uses `IsolationLevel.RepeatableRead`, which is not enough for this case: pass `IsolationLevel.Serializable`.

Two other options also ended at the right stock of 80 in a separate test, 3 of 3 runs each:

- **Lock the row** with `SELECT ... FOR UPDATE` (through `FromSql`, EF Core has no LINQ operator for it) inside a short transaction. Every handler that changes the row must lock it like this or use the atomic update, and this `DbContext` must not have loaded the row before: EF Core then [keeps the old values](https://learn.microsoft.com/en-us/ef/core/querying/tracking), also under the lock. So start with a new `DbContext`. In a separate test without a concurrency token, each of these two mistakes lost an update without an error, in 5 of 5 runs. With a token you get a `DbUpdateConcurrencyException` instead. The handlers wait for each other: with 50 ms of work each, twenty took 1.2 seconds. With an `xmin` token on the entity, name `xmin` in the query, because `select *` does not return it:

  ```
  await using var tx = await db.Database.BeginTransactionAsync(ct);
  var stock = (await db.Stock
      .FromSql($"""select *, xmin from "Stock" where "Id" = {id} for update""")
      .ToListAsync(ct)).Single();
  stock.Quantity -= 1;
  await db.SaveChangesAsync(ct);
  await tx.CommitAsync(ct);
  ```

  In another separate test, twenty handlers with this code went from 100 to 80 and none failed. With a plain read instead, and all twenty reading before the first save, 19 of the 20 failed with `DbUpdateConcurrencyException`. Always lock several rows in the same order: with two rows locked in opposite orders, 14 to 19 of 20 handlers failed with a deadlock (40P01), and with the rows in id order none did. If `EnableRetryOnFailure` is on, EF Core refuses the transaction above with an `InvalidOperationException`: run it inside the execution strategy, with a new `DbContext` per attempt, [as in the earlier sample](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html#twice).

- **Avoid the concurrency** by processing messages for the same product one at a time, for example with the product id as Kafka partition key or a per-key ordered consumer. I tested it inside one process, with every product tied to one reader, not with Kafka. If you use Kafka for this, still keep the token or the atomic update: when a slow handler loses its partition, [it can still be working while the new consumer starts](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html).

## Which one to use

As a rule of thumb, a token with retries suits rows that rarely see contention, such as an order that only receives messages about itself. It gets costly for hot rows such as a popular product's stock, a counter or a balance: use the atomic update there.

Change every handler that writes the row. One that still loads and saves without a token can [overwrite what the others saved](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html#what-to-do), without an error.

| Approach (20 concurrent handlers, 1 row) | Final quantity | Conflicts |
|---|---|---|
| Read, modify, `SaveChangesAsync` | 99 (19 lost) | none reported |
| `[Timestamp]` xmin token + retry | 80 | 84–86 (forced burst; 151–159 with durable commits) |
| `ExecuteUpdateAsync` with the rule in `WHERE` | 80 | 0 |

## Checklist

- [ ]  Every entity that concurrent handlers can modify has a concurrency token, is changed with a single atomic statement, or is only ever handled by one handler at a time per key.
- [ ]  On `DbUpdateConcurrencyException` the handler reloads and decides again, with a retry limit.
- [ ]  Counters, stock and balances use atomic updates, with the business rule in the `WHERE` clause and the message id stored in the same transaction.
- [ ]  A test overlaps two handlers against a real database; a test that never overlaps them cannot show any of this.

The same handlers also have to cope with the same message arriving twice: [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

`EnableRetryOnFailure` does not retry these conflicts: it retries transient database errors only, so the reload and retry is your own code. If you use it with an explicit transaction, each attempt needs an empty change tracker: [the retry that writes an orphan outbox message](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html).

Measured with 20 concurrent handlers on one row: [REPEATABLE READ and SERIALIZABLE turn the lost update into a 40001 error, and a retry is correct only if it repeats the read](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Correction, 23 December 2026: this article said "if you retry those conflicts with `EnableRetryOnFailure`". It does not retry a `DbUpdateConcurrencyException` (provider 10); the sentence now says so.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
