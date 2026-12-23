# Optimistic concurrency in event sourcing: how two requests both "succeed" and break your data

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html
- Summary: The lost update is the oldest concurrency bug in business software, and event sourcing does not prevent it by itself. Expected versions, retrying the decision instead of the write, and the same idea in EF Core and Marten.

Duong Quang Hung · 15 December 2026 · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

Picture two browser tabs. In one, a customer pays for their order. In the other, opened a minute earlier, they click "Cancel order". Both requests arrive at the server within the same few milliseconds. Both load the order and see it as **Placed**. Both check their business rule: a placed order can be paid, and a placed order can be cancelled. Both write.

Now the order is paid *and* cancelled. Money was taken for an order that will never ship, and every rule in the code was checked and passed.

This is the **lost update**, the oldest concurrency bug in business software. It does not need high traffic, only two writers and an unlucky millisecond. It is the fifth topic in a series on reliable message processing in .NET, and it sits underneath all the others: the [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), [retries](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html) and [ordering](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html) all assume that the events being published describe a history that actually makes sense. Concurrency control is what guarantees that.

## Why event sourcing does not save you by itself

Event sourcing has a reputation for avoiding update conflicts: events are only ever appended, never overwritten, so nothing gets lost. It is half true. Nothing is overwritten, but the bug above survives intact. Both requests append an event, `OrderPaid` and `OrderCancelled`, and the stream now contains a history where an order was cancelled after being paid, which your domain says is impossible.

The problem was never the overwrite. It was that each request made a **decision based on a state that was no longer current** by the time it wrote. Append-only storage records both decisions faithfully. Something has to reject the second one.

## Pessimistic or optimistic?

There are two ways to stop the second writer.

**Pessimistic locking** takes a lock before reading: `select ... for update` on the order row, and the second request waits until the first commits, then reads the new state. It is simple and correct, and it holds a database lock for the whole decision, including any slow call made in the middle of it. Under load, locks queue, and one slow request makes everyone behind it slow.

**Optimistic concurrency** takes no lock. Each writer remembers the version of the state it read, and the write succeeds only if the version is still the same. If someone else wrote first, the write fails, and the loser deals with it. It is ideal when conflicts are rare, which in most business systems they are: two people editing the same order at the same moment is unusual. It needs no locks held across code, and it works naturally with event streams, which already have a version.

## The expected-version check

In an event store, every event in a stream has a sequence number. The stream's version is the number of the last event. Appending says: "here are new events, and I decided them based on version N". The store accepts the append only if the stream is still at version N.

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

Back to the two tabs. Both load the order at version 1 (one event: `OrderPlaced`). The payment request appends `OrderPaid` as version 2 and commits. The cancel request tries to append `OrderCancelled` as version 2, and the unique constraint refuses it. The database itself guarantees that two writers cannot both append version N, without any lock held across application code.

[![Sequence diagram: two requests load order 42 at version 1; the payment appends version 2; the cancellation also tries version 2, is rejected by the unique constraint, reloads and returns 409](https://hunggithubuser.github.io/reliable-backend/blog/img/concurrency-conflict.svg)](https://hunggithubuser.github.io/reliable-backend/blog/img/concurrency-conflict.svg)

The second writer holds no lock while it decides. Its insert is refused (after waiting for the first transaction to end, if that is still open); it then reloads and decides again on the current state.

This is why a unique constraint is better than checking in code (`select max(version)` and compare). Two requests can both run the check, both see version 1, and both insert. The constraint is checked atomically by the database at insert time; the code check is a race.

There is a bonus that matters for this series: the event insert and the outbox insert are in **one transaction**. When the cancel request's event is rejected, its outbox message is rolled back with it. No message is ever published for a decision that lost. The repo has a test for exactly that:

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

That is the lost update again, with extra steps. The events were decided against version 1, where the order was Placed and cancelling was allowed. Appending them on top of version 2 skips the business rule check against the state that actually exists now, where the order is Paid.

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

The customer gets a clear answer ("this order is paid; request a refund") instead of a silently contradictory history. Notice that the retry needs no special conflict-resolution code. The business rules already know what to do with a Paid order. The concurrency check only has to make sure they are asked about the *current* state.

### Why pure decision functions matter here

This retry is only safe because `decide` is a **pure function**: state in, events out, no side effects. Running it twice costs nothing. If the decision function had sent an email or called a payment provider before returning its events, the retry would send the email twice, and a conflict would turn into a duplicate side effect. Keep decisions pure, return events, and let side effects happen downstream of the committed events: through the outbox and an [idempotent consumer](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), where duplicates are already handled.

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

Look again at the `Cancel` decider: cancelling an order that is already cancelled returns *no events*, not an error. `Pay` does the same for an already paid order. That makes the command idempotent, so two kinds of retry become harmless at once: the server's concurrency retry, and the client's retry after a timeout. A mobile app that sends "pay" twice because the first response was lost gets a success both times and one `OrderPaid` event in the stream.

### Bound the retries

The loop gives up after three attempts. If a stream is contended so heavily that three attempts are not enough, retrying harder will not help. That is a design signal, covered below.

## Conflicts the user should see

Server-side retries handle conflicts between requests that each make sense on any current state. A different kind of conflict needs the user: someone edits an order's delivery address in a form they opened ten minutes ago, while a colleague changed the same address in the meantime. Silently re-running the edit on the new state would overwrite the colleague's change, which is exactly the lost update we set out to prevent.

For those, carry the version to the client. HTTP has this built in: return the stream version as an `ETag`, require it back as `If-Match` on the update, and answer `412 Precondition Failed` when it no longer matches. The client shows "this order was changed by someone else; review the changes" instead of overwriting. Rule of thumb: **retry automatically when the command expresses an intent that can be re-evaluated** ("cancel this order"), **ask the user when it expresses a full replacement of data they saw** ("set the address to what is in this form").

## The same idea without hand-written SQL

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

`SaveChangesAsync` then includes the original value in the `WHERE` clause and throws `DbUpdateConcurrencyException` when no row matched. The retry rule is the same: catch it, reload the entity, re-apply the *command* (not the old property values), save again.

**Marten**, the PostgreSQL-backed document and event store, supports expected versions on stream appends and has `FetchForWriting`, which loads the current state of a stream and appends with an optimistic check against the version it loaded. If you are already on Marten or another event store, use its mechanism; the principle is identical.

## When conflicts are not rare

Optimistic concurrency assumes conflicts are rare. When retries start failing their attempts, the model is telling you something:

- **A stream that everyone writes to.** A single "inventory" stream for a popular product, or a "company account" stream that every employee's expense touches, will conflict constantly. The fix is usually to change the boundaries: split one hot stream into smaller ones (per warehouse, per day, per reservation), so unrelated writes stop colliding.
- **Long decisions.** If loading and deciding takes a second because it calls another service, the window for conflicts is a second long. Fetch the external data first, then load the stream and decide quickly.
- **Genuine contention.** Some things really are contended: the last ticket for a concert. There, a short pessimistic lock, or a queue that serializes commands per stream, can be the honest answer. Optimistic concurrency is a default, not a religion.

## Checklist

- [ ]  Every write states the version it was decided on, and the store rejects stale versions.
- [ ]  The check is enforced by the database (unique constraint, `xmin`, conditional update), not by a read-then-compare in code.
- [ ]  State change and outbox message commit in one transaction, so a rejected decision publishes nothing.
- [ ]  On conflict, the code reloads and **re-runs the decision**; it never re-sends the old events.
- [ ]  Decision functions are pure; side effects happen downstream of committed events.
- [ ]  Commands that are already satisfied return no events, so client and server retries are harmless.
- [ ]  Server-side retries are bounded; frequent exhaustion triggers a look at stream boundaries.
- [ ]  User-facing edits use `ETag` / `If-Match` and show conflicts instead of overwriting.
- [ ]  A test proves two writers on the same version cannot both win.

The event store, the retry loop and the tests are in **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**.

*I help teams make their .NET message processing reliable: reliability reviews and part-time backend work. More at [Reliable Backend](https://hunggithubuser.github.io/reliable-backend/).*

Measured with twenty parallel handlers on PostgreSQL, including the atomic-update alternative: [lost updates in parallel .NET message handlers](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
