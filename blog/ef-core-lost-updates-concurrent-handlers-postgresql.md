# Lost updates in parallel .NET message handlers: measured with EF Core on PostgreSQL

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Tested: Tested with EF Core 10 and Npgsql.EntityFrameworkCore.PostgreSQL 10.0.1 on PostgreSQL 17 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html
- Summary: Twenty concurrent handlers reserve stock with EF Core: without a concurrency token 19 of 20 updates vanish silently; an xmin token with retries is correct but hit 84-86 conflicts in a forced worst-case burst; ExecuteUpdateAsync with the rule in WHERE is correct with none. Tested on PostgreSQL 17.

Duong Quang Hung · 16 December 2026 · Tested with EF Core 10 and Npgsql.EntityFrameworkCore.PostgreSQL 10.0.1 on PostgreSQL 17 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/LostUpdateTests.cs)

A burst of `OrderPlaced` messages arrives, a consumer processes them in parallel, and each handler reserves stock for the same popular product with the usual EF Core code: load the row, subtract, `SaveChangesAsync`. Every handler succeeds, nothing is logged, and the stock count is wrong. I measured how wrong, and what the fixes cost, with EF Core 10 and Npgsql against real PostgreSQL 17, in [three tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/LostUpdateTests.cs). The concept, and how it applies to event sourcing, is in [optimistic concurrency in event sourcing](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html); this post is the measurement.

The setup: one product with quantity 100, twenty handlers each reserving one unit. A `Barrier` makes all twenty read the row before any of them writes, so the overlap is guaranteed rather than left to timing. Real traffic overlaps less neatly, but it only takes two handlers.

## Without a concurrency token: 19 of 20 reservations disappear

```csharp
var stock = await db.Stock.SingleAsync(s => s.Id == id);
stock.Quantity -= 1;
await db.SaveChangesAsync();
```

All twenty handlers read 100, all twenty write 99, and all twenty `SaveChangesAsync` calls succeed. The final quantity is **99 instead of 80**: 19 reservations lost, with no exception anywhere. EF Core's `UPDATE` sets the new value it calculated; it has no way to know the value it read is stale. Same result in both runs.

## With xmin as concurrency token: correct, but 84–86 conflicts for 20 updates

```csharp
public class Stock
{
    public int Id { get; set; }
    public int Quantity { get; set; }

    [Timestamp]
    public uint Version { get; set; } // mapped to PostgreSQL's xmin system column
}
```

With a `uint` marked `[Timestamp]`, Npgsql [maps it to PostgreSQL's `xmin`](https://www.npgsql.org/efcore/modeling/concurrency.html), a system column holding the id of the transaction that wrote the current row version, so it changes with every committed update and no extra column is needed. EF Core adds the version it read to the `WHERE` clause, and when no row matches, `SaveChangesAsync` throws `DbUpdateConcurrencyException`. Each handler catches it, loads the row again with a new `DbContext`, and retries.

The final quantity is **80**, every reservation applied. But it took **84 and 86 conflicts** (two runs) to apply 20 updates, and each conflict costs a failed `UPDATE` plus a new `SELECT`. That number is a worst case made by the test: the barrier forces the first round to collide completely (19 conflicts), and the later retries run unsynchronised, so how often they collide again depends on timing. With more handlers on one row it is expected to grow, roughly quadratically in the worst case, though I only measured 20. As a rule of thumb, a token with retries suits rows that rarely see contention, such as an order edited by its own customer, and gets costly for hot rows such as a popular product's stock, a counter or a balance. (The test's retry loop has no limit, for brevity; real code needs one.)

The retry has to repeat the read and the decision, not just the save: rerunning `SaveChangesAsync` with the same entity fails again, because it still carries the version it read. And it needs a limit, so a handler under heavy contention eventually gives up and lets the message go to [the retry and dead-letter path](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).

## With an atomic update: correct, no conflicts, no retries

```csharp
var updated = await db.Stock
    .Where(s => s.Id == id && s.Quantity > 0)          // the business rule, checked by the database
    .ExecuteUpdateAsync(u => u.SetProperty(s => s.Quantity, s => s.Quantity - 1));

if (updated == 0)
    return ReservationResult.OutOfStock; // reject the reservation
```

This sends one statement, roughly `UPDATE stock SET quantity = quantity - 1 WHERE id = @id AND quantity > 0`. Under PostgreSQL's default READ COMMITTED isolation, a concurrent `UPDATE` waits for the row lock and then re-checks the `WHERE` clause against the row as the previous writer left it, so handlers queue for a moment instead of overwriting each other, and the stock rule is checked against the current value. (Under REPEATABLE READ or SERIALIZABLE the same statement raises a serialization failure instead.) Final quantity **80**, zero conflicts, zero retries, one round trip per handler. The rule "never below zero" moves into the `WHERE` clause, and the affected row count tells the handler whether it won.

The limit: it only works when the change can be expressed as one statement on the current values. When the decision needs the loaded entity, several rows or domain logic, the concurrency token with a retry is the right tool.

Two other options, not tested here: lock the row with `SELECT ... FOR UPDATE` (through `FromSql`, EF Core has no LINQ operator for it) inside a short transaction, keeping in mind the lock is held until commit and several rows must always be locked in the same order to avoid deadlocks; or avoid the concurrency altogether by processing messages for the same product one at a time, for example with the product id as Kafka partition key or a per-key ordered consumer.

## Which one to use

| Approach (20 concurrent handlers, 1 row) | Final quantity | Conflicts |
|---|---|---|
| Read, modify, `SaveChangesAsync` | 99 (19 lost) | none reported |
| `[Timestamp]` xmin token + retry | 80 | 84–86 (forced worst case) |
| `ExecuteUpdateAsync` with the rule in `WHERE` | 80 | 0 |

## Checklist

- [ ]  Every entity that concurrent handlers can modify has a concurrency token, is changed with a single atomic statement, or is only ever handled by one handler at a time per key.
- [ ]  On `DbUpdateConcurrencyException` the handler reloads and decides again, with a retry limit.
- [ ]  Counters, stock and balances use atomic updates, with the business rule in the `WHERE` clause.
- [ ]  A test overlaps two handlers against a real database; a test that never overlaps them cannot show any of this.

The same handlers also have to cope with the same message arriving twice: [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

`EnableRetryOnFailure` does not retry these conflicts: it retries transient database errors only, so the reload and retry is your own code. If you use it with an explicit transaction, each attempt needs an empty change tracker: [the retry that writes an orphan outbox message](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html).

Measured with 20 concurrent handlers on one row: [REPEATABLE READ and SERIALIZABLE turn the lost update into a 40001 error, and a retry is correct only if it repeats the read](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Correction, 23 December 2026: this article said "if you retry those conflicts with `EnableRetryOnFailure`". It never retries a `DbUpdateConcurrencyException`; the sentence now says so.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
