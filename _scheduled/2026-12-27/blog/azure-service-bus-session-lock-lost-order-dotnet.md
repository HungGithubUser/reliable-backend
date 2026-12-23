# Azure Service Bus session lock lost in .NET: stalls and out-of-order messages

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-session-lock-lost-order-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-27
- Tested: Measured with an Azure Service Bus emulator Testcontainers test; Tested with Azure.Messaging.ServiceBus 7.21.0 on the emulator
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-session-lock-lost-order-dotnet.html
- Summary: Tested with Azure.Messaging.ServiceBus 7.21.0 on the emulator: with lock renewal off, a slow handler stalled the session, and with two processors m1 ran twice and out of order.

Duong Quang Hung · 27 December 2026 · Measured with [an Azure Service Bus emulator Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/AzureServiceBus.Tests/ServiceBusSessionLockLostTests.cs)

You use sessions in Azure Service Bus because you want messages for one key, an order or a customer, handled in order. The session lock is what makes that promise work: one receiver holds the session, and nobody else gets its messages. So what happens when your handler is slower than the lock? I tested this with Azure.Messaging.ServiceBus 7.21.0 against the Service Bus emulator 2.0.1, in [five tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/AzureServiceBus.Tests/ServiceBusSessionLockLostTests.cs). The short version: with auto-renewal off, the session stalled for the 30 s I watched; with two processors, a message was applied twice and the stale copy landed after the newer ones. The double apply needs renewal turned off or failing. A guard in the handler fixes the second problem. All timings below (5.1 s, 8.5 s, 6.0 s) are from the emulator.

## The setup

Every test uses a queue with `RequiresSession` true, a lock duration of 5 s and `MaxDeliveryCount` 10. One session, `s1`, holds three messages: m1, m2, m3, in that order. The handler of m1 works 8 s on its first delivery, which is longer than the lock. Every other delivery works 0.3 s. All five tests passed in 4 of 4 runs.

The processor is a `ServiceBusSessionProcessor` with one session and one call at a time, so order is the only thing in play:

```
var p = client.CreateSessionProcessor(queue, new ServiceBusSessionProcessorOptions
{
    MaxConcurrentSessions = 1,
    MaxConcurrentCallsPerSession = 1,
    AutoCompleteMessages = false,
    MaxAutoLockRenewalDuration = renewal,
    SessionIdleTimeout = TimeSpan.FromSeconds(3),
});
```

The handler subscribes to `SessionLockLostAsync`, does its work, applies a side effect, and then completes the message. The test records whether the complete worked.

## Case 1: no auto-renewal, one processor

I set `MaxAutoLockRenewalDuration` to `TimeSpan.Zero`. Results:

- `SessionLockLostAsync` fired at about 5.1 s.
- `CompleteMessageAsync` at 8 s threw **`ObjectDisposedException`**, not a `ServiceBusException` with `SessionLockLost`.
- m1's side effect was applied once.
- For the 30 s I watched, m1 was **not redelivered** and m2 and m3 were **never processed**. `ProcessErrorAsync` kept getting `Receive: ObjectDisposedException`.

That is a stuck session, for the 30 s we watched. I did not watch longer, so I cannot say whether it ever recovers on its own. What I can say is that nothing in the handler shows it: no handler exception, only `ProcessErrorAsync` noise with the same disposed-object message.

```
var rec = Assert.Single(s.Recs);
Assert.Equal(("m1", 1, "applied", "ObjectDisposedException"), (rec.Body, rec.Dc, rec.SideEffect, rec.Complete));
Assert.Single(s.LockLost);
Assert.Equal(new[] { "m1" }, s.Commits);
Assert.NotEmpty(s.Errors);
Assert.All(s.Errors, e => Assert.StartsWith("A Receive: ObjectDisposedException", e));
```

## Case 2: default renewal

With the default `MaxAutoLockRenewalDuration` of 5 minutes (the test asserts that value on a fresh options object), the same 8 s handler is fine. m1 had `DeliveryCount` 1 and completed at about 8.5 s, then m2 and m3 followed in order. No lock-lost event and no errors.

Excerpts from the test:

```
var options = new ServiceBusSessionProcessorOptions();
Assert.Equal(TimeSpan.FromMinutes(5), options.MaxAutoLockRenewalDuration);  // the default, untouched
...
Assert.Equal(Bodies, s.Commits);
Assert.Empty(s.LockLost);
Assert.Empty(s.Errors);
```

So the default protects you. The danger is in turning it off, or in setting it shorter than your slowest handler.

## Case 3: two processors, order breaks

Now run two processors on the same queue, both with renewal off. Processor A starts and takes the session. B starts one second later. Timeline from the run:

- A loses the session lock at about 5.1 s.
- B acquires the session at about 5.1 s and processes m1 (`DeliveryCount` 2), m2 and m3, all done by about 6.0 s.
- A is still inside its first m1. It finishes at 8 s, and its complete throws `ObjectDisposedException`.

Why case 1 stalls and case 3 does not: A's own receive loop is dead (`ObjectDisposedException`), while the broker hands the session to another receiver. In case 3 that receiver is B. What happens to A afterwards was not tested.

The side effects, in the order they happened: **m1, m2, m3, m1**. m1 was applied twice, and the stale m1 landed after m3. If m1 was "set the address" and m3 was "change the address again", your data now holds the old address.

```
Assert.Equal(new[] { "m1", "m2", "m3", "m1" }, s.Commits);    // m1 twice, the second time after m3: order broken
```

Nothing was wrong with the broker here. It did what it promises: it gave the session to B once A's lock was gone. A was told: `SessionLockLostAsync` fired at about 5.1 s. But the handler ignored it and kept working. The tests' handler does not react to the event, so A went on to apply its side effect.

## Case 4: the fix in the handler

The broker cannot stop a slow handler from finishing its work, so the handler has to protect the side effect. The test keeps the last applied sequence number per session. `seq` is a per-session counter the sender stamps in `ApplicationProperties["seq"]`. Do not use the broker's `message.SequenceNumber` for this: it is not a gap-free per-session counter. In a real system the last applied number is stored with the side effect, in the same transaction.

```
lock (gate)
{
    // Check and write happen under one lock: in production, one conditional update.
    if (guard && seq <= lastSeq) effect = $"skipped duplicate (seq {seq}, last applied {lastSeq})";
    else if (guard && seq > lastSeq + 1) throw new InvalidOperationException($"gap: seq {seq} after {lastSeq}; abandon, do not skip");
    else { lastSeq = seq; Commits.Enqueue(body); effect = "applied"; }
}
```

With the guard on, the same two-processor run ended with m1, m2, m3 applied exactly once and in order. A's stale m1 was skipped, and its complete still threw `ObjectDisposedException`, which is fine: the message was already completed by B.

```
Assert.Equal(Bodies, s.Commits);                              // each message applied once, in order
Assert.StartsWith("skipped", a1.SideEffect);                   // the stale first delivery of m1 was recognised and dropped
Assert.Equal("ObjectDisposedException", a1.Complete);
```

The test uses an in-memory lock and a counter, so treat it as the shape of the fix, not as production code. Skip (and complete) only duplicates, where `seq` is at most the last applied. On a gap, where `seq` is more than last + 1, abandon or alert and never skip, or a message after a dead-lettered one is silently lost. The check and the write must be atomic, for example one conditional `UPDATE ... WHERE last_seq = @expected` in the same transaction as the side effect. Otherwise A's stale m1 and B's redelivered m1 can both pass.

## Case 5: a plain session receiver

Without the processor, with a `ServiceBusSessionReceiver`, I received m1, waited 6 s (the 5 s lock plus one), and then tried to settle it. Both `CompleteMessageAsync` and `RenewSessionLockAsync` threw `ObjectDisposedException`. The receiver was closed (observed) once the lock expired, so you cannot renew a lock that is already gone. A new receiver got the session back with m1 first, `DeliveryCount` 2.

```
var ex = await Assert.ThrowsAnyAsync<Exception>(() => receiver.CompleteMessageAsync(m1));
var renew = await Assert.ThrowsAnyAsync<Exception>(() => receiver.RenewSessionLockAsync());
Assert.IsType<ObjectDisposedException>(ex);
Assert.IsType<ObjectDisposedException>(renew);
```

## A caveat about the emulator

All of this ran on the emulator. The error was `ObjectDisposedException` every time. I did not test real Azure, where the same situation may surface as a `ServiceBusException` with `Reason` equal to `SessionLockLost`. Catch both. The test file does this in its complete call:

```
try { await args.CompleteMessageAsync(args.Message); complete = "ok"; }
catch (ServiceBusException e) { complete = $"ServiceBusException Reason={e.Reason}"; }
catch (Exception e) { complete = e.GetType().Name; }
```

Microsoft says [the emulator is for local development and testing only](https://learn.microsoft.com/azure/service-bus-messaging/overview-emulator), so do not read the timings above as a statement about the cloud service.

## What to do

- **Keep `MaxAutoLockRenewalDuration` longer than your worst handler time.** The default is 5 minutes; set it longer than the worst handler time (`Timeout.InfiniteTimeSpan` is allowed). Do not set it to zero.
- **Assume renewal can still fail.** A network problem or a process pause can lose the lock even with renewal on (general knowledge, not tested here), and case 3 shows what follows.
- **Make the handler idempotent and order-aware.** Store a per-session sequence or version in the same transaction as the side effect. Skip only duplicates; on a gap, abandon or alert.
- **Handle both exception types** when you complete a message: `ServiceBusException` (check `Reason`) and `ObjectDisposedException`. A failed complete after the side effect means the message will come back, so the idempotent handler is what makes that safe.
- **Log `SessionLockLostAsync` and watch `ProcessErrorAsync`.** In case 1 they were the only signs of a stalled session. The SDK's remarks on `MaxAutoLockRenewalDuration` say renewal can go on briefly after a message completes and cause a few false `SessionLockLost` exceptions, so a lock-lost error in `ProcessErrorAsync` is a reason to look, not proof of a duplicate.
- **Stop work when the lock is lost.** Use the `SessionLockLostAsync` event (or `args.CancellationToken`) to stop before side effects. The tests' handler does not do this.
- **Alert on a session that stops moving.** A queue with messages and nobody completing them is the outside view of case 1.

## Checklist

- [ ]  `MaxAutoLockRenewalDuration` is longer than the slowest handler, and not zero.
- [ ]  Handlers store a per-session sequence or version with the side effect and skip stale or repeated messages.
- [ ]  Complete handles both `ServiceBusException` and `ObjectDisposedException`.
- [ ]  `SessionLockLostAsync` and `ProcessErrorAsync` are logged.
- [ ]  Something alerts when messages wait in a session queue and none are completed.

## Test it yourself

The tests are in [`ServiceBusSessionLockLostTests.cs`](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/AzureServiceBus.Tests/ServiceBusSessionLockLostTests.cs). You need the .NET 10 SDK and Docker. The file starts the emulator 2.0.1 through Testcontainers.ServiceBus (the emulator container also starts SQL Server) and uses Azure.Messaging.ServiceBus 7.21.0. Running it accepts the emulator license on your behalf. The five tests are:

- `Handler_slower_than_session_lock_without_renewal`
- `Handler_slower_than_session_lock_with_default_renewal`
- `Two_processors_compete_for_the_session_after_lock_loss`
- `Ordered_idempotent_guard_under_lock_loss`
- `Plain_session_receiver_complete_after_lock_expiry`

Each test prints its timeline, but the output shows only with `dotnet test --filter "FullyQualifiedName~ServiceBusSessionLockLost" --logger "console;verbosity=detailed"`. I ran the suite four times and all five passed each time.

Related: [Azure Service Bus peek-lock with a slow handler](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html). All the checks in one place: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
