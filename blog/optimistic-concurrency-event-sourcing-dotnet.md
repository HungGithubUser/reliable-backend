# Optimistic concurrency in event sourcing: how two requests both "succeed" and break your data

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html
- Summary: Append with the version you read: a unique (stream_id, version) lets one writer win. The loser must reload and decide again, not resend its events.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 15 December 2026 · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

Picture two browser tabs. In one, a customer pays for their order. In the other, opened a minute earlier, they click "Cancel order". Both requests load the order, both see it as **Placed**, both pass their business rule, and both write. Now the order is paid *and* cancelled: money was taken for an order that will never ship, and every rule in the code was checked and passed.

This is the **lost update**. Event sourcing does not prevent it by itself: an append-only stream records both decisions. Two things together do:

- **[Append with the version you read](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html#expected-version).** A unique constraint on `(stream_id, version)` lets only one of the two writers append the next version.
- **[When you lose, reload and decide again](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html#retry).** Never send the old events again with a new version number.

The code below is C# on PostgreSQL, without a framework. [EF Core and Marten](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html#ef-marten) have the same check built in. Other posts in this series build on the events this check protects: [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), [retries](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html) and [ordering](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html).

## Why event sourcing does not save you by itself

Events are only ever appended, never overwritten, so it is easy to think nothing gets lost. But the stream now holds both `OrderPaid` and `OrderCancelled`, which your domain says is impossible.

The problem was never the overwrite. It was that each request made a **decision based on a state that was no longer current** by the time it wrote. Something has to reject the second one.

## Pessimistic or optimistic?

There are two ways to stop the second writer.

**Pessimistic locking** takes a lock before reading: `select ... for update` on the order row. The second request waits until the first commits, then reads the new state. It is simple, and correct if every writer of that row takes the lock before it reads, but it holds a database lock for the whole decision, including any slow call made in the middle of it. Under load, locks queue, and one slow request makes everyone behind it slow.

**Optimistic concurrency** takes no lock while it decides. Each writer remembers the version of the state it read, and the write succeeds only if the version is still the same. If someone else wrote first, the write fails, and the loser deals with it. It fits when conflicts are rare, which in most business systems they are, and it fits event streams, which already have a version.

## The expected-version check: let the database refuse the second writer

In an event store, every event in a stream has a sequence number, and the stream's version is the number of the last event. An append says: "here are new events, and I decided them based on version N". The store accepts it only if the stream is still at version N.

In [reliable-orders](https://github.com/HungGithubUser/reliable-orders), the example service behind this series, the database does the checking with a constraint:

```sql
create table events (
    global_position bigserial primary key,
    stream_id       uuid        not null,
    version         int         not null,
    type            text        not null,
    data            jsonb       not null,
    created_at      timestamptz not null default now(),
    unique (stream_id, version)            -- optimistic concurrency: two writers cannot both append version N
);
```

The append numbers new events from the expected version and lets the constraint reject a conflict:

```csharp
var version = expectedVersion;
foreach (var e in events)
{
    version++;
    // insert into events (stream_id, version, type, data) ...
    try
    {
        await insertEvent.ExecuteNonQueryAsync(ct);
    }
    catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
    {
        throw new ConcurrencyException(streamId, expectedVersion);
    }
    // insert into outbox ... (same transaction)
}
await tx.CommitAsync(ct);
```

The constraint rejects only a version that already exists. If the expected version can come from a client, as with [`If-Match`](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html#if-match) below, also reject one that is higher than the current version. Otherwise the insert succeeds and leaves a gap in the stream.

Back to the two tabs. Both load the order at version 1 (one event: `OrderPlaced`). The payment request appends `OrderPaid` as version 2 and commits. The cancel request tries to append `OrderCancelled` as version 2, and the unique constraint refuses it.

[![Sequence diagram: two requests load order 42 at version 1; the payment appends version 2; the cancellation also tries version 2, is rejected by the unique constraint, reloads and returns 409](https://hunggithubuser.github.io/reliable-backend/blog/img/concurrency-conflict.svg)](https://hunggithubuser.github.io/reliable-backend/blog/img/concurrency-conflict.svg)

The second writer holds no lock while it decides. Its insert is refused (after waiting for the first transaction to end, if that is still open); it then reloads and decides again on the current state.

### Why not check the version in code?

With `select max(version)` and a compare, two requests can both run the check, both see version 1, and both insert. The code check is a race; the database checks the constraint atomically at insert time.

### A rejected decision publishes nothing

The event insert and the outbox insert are in **one transaction**. When the cancel request's event is rejected, its outbox message is rolled back with it, so no message is ever published for a decision that lost. The repo has a test for exactly that:

```csharp
[Fact]
public async Task A_rejected_append_leaves_no_outbox_message_behind()
{
    var store = new EventStore(infra.Db);
    var id = Guid.NewGuid();
    await store.AppendAsync(id, 0, [Placed(id)], default);

    await Assert.ThrowsAsync<ConcurrencyException>(() => store.AppendAsync(id, 0, [Placed(id)], default));

    Assert.Equal(1, await infra.CountAsync("select count(*) from events where stream_id = $1", id));
    Assert.Equal(1, await infra.CountAsync("select count(*) from outbox where stream_id = $1", id));
}
```

## Retry the decision, not the write

The cancel request has lost the race. What now? The tempting fix is to retry the append with the new version:

```csharp
catch (ConcurrencyException)
{
    var (_, latest) = await store.LoadAsync(id, ct);
    await store.AppendAsync(id, latest, events, ct);   // WRONG: re-sends the old decision
}
```

That is the lost update again. The events were decided against version 1, where the order was Placed and cancelling was allowed. Appending them on top of version 2 skips the business rule check against the state that exists now, where the order is Paid.

The correct retry reloads the state and **runs the decision again**:

```csharp
// Load -> decide -> append with the version we loaded. If someone else appended in between,
// reload and decide again on the fresh state instead of overwriting their change.
private async Task HandleAsync(Guid id, Func<OrderState, OrderEvent[]> decide, CancellationToken ct)
{
    for (var attempt = 1; ; attempt++)
    {
        var (state, version) = await store.LoadAsync(id, ct);
        var events = decide(state);
        try
        {
            await store.AppendAsync(id, version, events, ct);
            return;
        }
        catch (ConcurrencyException) when (attempt < MaxAttempts)
        {
            // retry on fresh state
        }
    }
}
```

Each attempt needs its own transaction, as here: after the unique violation, PostgreSQL refuses every further command in the old one ([`25P02`](https://www.postgresql.org/docs/current/errcodes-appendix.html)) until it is rolled back.

On the second attempt, the cancel request loads version 2, sees a Paid order, and the decision function says no:

```csharp
public static OrderEvent[] Cancel(OrderState s, Guid id, string reason, DateTimeOffset now) => s.Status switch
{
    OrderStatus.Placed => [new OrderCancelled(id, reason, now)],
    OrderStatus.Cancelled => [],
    OrderStatus.Paid => throw new DomainException("A paid order needs a refund, not a cancellation"),
    _ => throw new DomainException($"Order {id} does not exist"),
};
```

The customer gets a clear answer ("this order is paid; request a refund") instead of a silently contradictory history. The retry needs no special conflict-resolution code: the business rules already know what to do with a Paid order, as long as they are asked about the *current* state.

### Keep the decision pure, or the retry repeats its side effects

This retry is only safe because `decide` is a **pure function**: state in, events out, no side effects. If it had sent an email or called a payment provider before returning its events, the retry would do that twice. Let side effects happen downstream of the committed events: through the outbox and an [idempotent consumer](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), where duplicates are already handled.

Pure deciders are also the easiest code in the system to test. The reliable-orders decider tests need no database, no mocks and no setup beyond a list of past events:

```csharp
[Fact]
public void A_paid_order_cannot_be_cancelled()
{
    var history = Given(new OrderPlaced(Id, "c-1", 25m, Now), new OrderPaid(Id, "pay-1", Now));
    Assert.Throws<DomainException>(() => OrderDecider.Cancel(history, Id, "changed my mind", Now));
}
```

### Idempotent commands make retries free

Look again at the `Cancel` decider: cancelling an order that is already cancelled returns *no events*, not an error. `Pay` does the same for an order that was already paid with the same `paymentId`. A second payment with another id is not a retry: it is rejected with an error, because it needs a refund or an alert.

Returning no events makes two kinds of retry harmless: the server's concurrency retry, and the client's retry after a timeout. A mobile app that sends "pay" twice because the first response was lost gets a success both times, and the stream gets one `OrderPaid`.

### Bound the retries

The loop gives up after three attempts. If a stream is contended so heavily that three attempts are not enough, retrying harder will not help. That is [a design signal](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html#hot-stream).

## Conflicts the user should see

A server-side retry works when the request still makes sense on the new state. A different kind of conflict needs the user: someone edits an order's delivery address in a form they opened ten minutes ago, while a colleague changed the same address in the meantime. Silently re-running the edit would overwrite the colleague's change, which is exactly the lost update we set out to prevent.

For those, carry the version to the client. HTTP has this built in:

1. Return the stream version as an `ETag`, and require it back as `If-Match` on the update. Without the header, answer [`428 Precondition Required`](https://www.rfc-editor.org/rfc/rfc6585#section-3).
2. Append with *that* version as the expected version, not with the one you just loaded.
3. Answer `412 Precondition Failed` when it no longer matches. The client shows "this order was changed by someone else; review the changes" instead of overwriting.

Rule of thumb: **retry automatically when the command expresses an intent that can be re-evaluated** ("cancel this order"), **ask the user when it expresses a full replacement of data they saw** ("set the address to what is in this form").

## The same check in EF Core and Marten

You do not need a custom event store to get this.

**EF Core** supports optimistic concurrency with concurrency tokens. On PostgreSQL, Npgsql can use the built-in `xmin` system column, which changes on every update, so you do not even need an extra column (see [Npgsql: concurrency tokens](https://www.npgsql.org/efcore/modeling/concurrency.html)):

```csharp
public class Order
{
    public Guid Id { get; set; }
    public OrderStatus Status { get; set; }

    [Timestamp]
    public uint Version { get; set; }   // mapped to PostgreSQL's xmin by Npgsql
}
```

`SaveChangesAsync` then includes the original value in the `WHERE` clause and throws `DbUpdateConcurrencyException` when no row matched. It checks only the rows that the save updates or deletes. If you only add an order line in another table, a cancellation at the same moment is not noticed, so change a column of the `Order` row in the same save (from the docs, not tested). The retry rule is the same: catch it, reload the entity, re-apply the *command* (not the old property values), save again. Use a new `DbContext` for each attempt. In the old one, the same query [does not overwrite the values it already tracks](https://learn.microsoft.com/en-us/ef/core/querying/tracking), so you would decide on the old state again (from the docs, not tested here).

**Marten**, the PostgreSQL-backed document and event store, supports expected versions on stream appends and has `FetchForWriting`, which loads the current state of a stream and appends with an optimistic check against the version it loaded. On a conflict, `SaveChangesAsync` throws a `ConcurrencyException`; load the stream again in a new session and decide again.

Prefer `FetchForWriting` to `Append(streamId, expectedVersion, events)`. [My example](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html#expected-version) takes the version you read, but in `Append`, `expectedVersion` is [the version *after* your events are appended](https://martendb.io/events/appending#appending-with-an-expected-version): the version you read plus the number of new events. Everything here about Marten is from its docs, not tested.

If you use another event store, use its mechanism; the principle is identical.

## When conflicts are not rare

When commands keep running out of attempts, the model is telling you something:

- **A stream that everyone writes to.** A single "inventory" stream for a popular product, or a "company account" stream that every employee's expense touches, will conflict constantly. The fix is usually to change the boundaries: split one hot stream into smaller ones (per warehouse, per day, per reservation), so unrelated writes stop colliding.
- **Long decisions.** If loading and deciding takes a second because it calls another service, the window for conflicts is a second long. Fetch the external data first, then load the stream and decide quickly.
- **Genuine contention.** Some things really are contended: the last ticket for a concert. There, a short pessimistic lock, or a queue that serializes commands per stream, can be the honest answer.

## Checklist

- [ ]  Every write states the version it was decided on, and the store rejects stale versions.
- [ ]  The check is enforced by the database (unique constraint, `xmin`, conditional update), not by a read-then-compare in code; 0 rows updated counts as a conflict.
- [ ]  State change and outbox message commit in one transaction, so a rejected decision publishes nothing.
- [ ]  On conflict, the code reloads and **re-runs the decision**; it never re-sends the old events.
- [ ]  Decision functions are pure; side effects happen downstream of committed events.
- [ ]  Commands that are already satisfied return no events, so client and server retries are harmless.
- [ ]  Server-side retries are bounded; frequent exhaustion triggers a look at stream boundaries.
- [ ]  User-facing edits use `ETag` / `If-Match` and show conflicts instead of overwriting.
- [ ]  A test proves two concurrent writers on the same version cannot both win.

The event store, the retry loop and the tests are in **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**.

*I help teams make their .NET message processing reliable: reliability reviews and part-time backend work. More at [Reliable Backend](https://hunggithubuser.github.io/reliable-backend/).*

Measured with twenty parallel handlers on PostgreSQL, including the atomic-update alternative: [lost updates in parallel .NET message handlers](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Written with AI tools.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
