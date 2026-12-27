# Azure Service Bus session lock lost in .NET: stalls and out-of-order messages

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-session-lock-lost-order-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-27
- Tested: Measured with an Azure Service Bus emulator Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-session-lock-lost-order-dotnet.html
- Summary: With lock renewal off, a slow handler stalled the session on SDK 7.21.0 and, with two processors, broke the order. With default renewal, all in order.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 27 December 2026 · Measured with [an Azure Service Bus emulator Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/AzureServiceBus.Tests/ServiceBusSessionLockLostTests.cs)

You use sessions in Azure Service Bus because you want messages for one key, an order or a customer, handled in order. The session lock is what makes that promise work: one receiver holds the session, and nobody else gets its messages. So what happens when your handler is slower than the lock?

**With the default lock renewal, nothing: all messages completed, in order.** With auto-renewal off, two things went wrong:

- **One processor:** the session stalled for the 30 s I watched. This is [a bug in SDK version 7.21.0](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-session-lock-lost-order-dotnet.html#stuck). On 7.20.2 the session came back by itself, but the slow message was still applied twice.
- **Two processors:** a message was applied twice, and the stale copy landed after the newer ones. [A guard in the handler](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-session-lock-lost-order-dotnet.html#guard) fixes this one.

So keep renewal on, for longer than you hold one session, not only one message. Renewal can also fail, so add the guard too. If you run 7.21.0 with session processors, go back to 7.20.2 or [replace a stuck processor](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-session-lock-lost-order-dotnet.html#stuck): a lost connection can trigger the bug as well.

I tested this with Azure.Messaging.ServiceBus 7.21.0 against the Service Bus emulator 2.0.1, in [five tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/AzureServiceBus.Tests/ServiceBusSessionLockLostTests.cs). I then ran the same scenarios three times on 7.20.2 to compare. Unless a section says otherwise, the results are from 7.21.0. All timings below (such as 5.1 s, 8.5 s and 6.1 s) are from the emulator, not from the cloud service.

## The setup: an 8 s handler and a 5 s lock

Every test uses a queue with `RequiresSession` true, a lock duration of 5 s and `MaxDeliveryCount` 10. One session, `s1`, holds three messages: m1, m2, m3, in that order. The handler of m1 works 8 s on its first delivery, which is longer than the lock. Every other delivery works 0.3 s.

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

## Case 1: no auto-renewal, one processor: the session stalls

I set `MaxAutoLockRenewalDuration` to `TimeSpan.Zero`. Results:

- `SessionLockLostAsync` fired at about 5.1 s.
- `CompleteMessageAsync` at 8 s threw **`ObjectDisposedException`**, not a `ServiceBusException` with `SessionLockLost`.
- m1's side effect was applied once.
- For the 30 s I watched, m1 was **not redelivered** and m2 and m3 were **never processed**. `ProcessErrorAsync` kept getting `Receive: ObjectDisposedException`.

The processor does not stop or say that it is stuck. The signs are the lock-lost event, the failed complete in the handler, and then only `ProcessErrorAsync` repeating the same disposed-object message. The tests' handler catches the failed complete, so nothing else shows it.

```
var rec = Assert.Single(s.Recs);
Assert.Equal(("m1", 1, "applied", "ObjectDisposedException"), (rec.Body, rec.Dc, rec.SideEffect, rec.Complete));
Assert.Single(s.LockLost);
Assert.Equal(new[] { "m1" }, s.Commits);
Assert.NotEmpty(s.Errors);
Assert.All(s.Errors, e => Assert.StartsWith("A Receive: ObjectDisposedException", e));
```

### Why it stays stuck: a bug in 7.21.0

If your log repeats this error with `ErrorSource` `Receive`, you probably have this bug:

```
System.ObjectDisposedException: ServiceBusReceiver has already been closed
and cannot perform the requested operation.
```

The text is from [Azure SDK issue 63538](https://github.com/Azure/azure-sdk-for-net/issues/63538) (line break added), which describes the same loop as a regression from 7.20.2. I did not watch longer than 30 s, but others did. People there report production processors that stayed stuck for days, until a restart. The cause does not have to be a slow handler: a dropped connection did it too.

I ran the same case on 7.20.2, three times. The complete threw a `ServiceBusException` with `SessionLockLost`, `ProcessErrorAsync` was called once, and the processor took the session again. At about 9.8 s m1 was redelivered, and by 10.8 s all three messages were completed. The side effects were m1, m1, m2, m3: no stall, but m1 was still applied twice.

**The issue is closed, but the fix is not on NuGet yet.** It was [merged on 19 November 2026](https://github.com/Azure/azure-sdk-for-net/pull/63611). On 26 December 2026, 7.21.0 is still the newest release, and the [changelog](https://github.com/Azure/azure-sdk-for-net/blob/main/sdk/servicebus/Azure.Messaging.ServiceBus/CHANGELOG.md) lists the fix under 7.22.0-beta.1, marked as unreleased. Until it is out, the issue gives two ways around it:

- **Stay on 7.20.2** if you use session processors. Another package can bring in 7.21.0 for you: [MassTransit 9.3.1](https://www.nuget.org/packages/MassTransit.Azure.ServiceBus.Core/9.3.1), for example, needs 7.21.0 or newer; 9.2.0 still accepts 7.20.2. `dotnet list package --include-transitive` shows the version you really use.
- **Replace the processor.** When `ProcessErrorAsync` gets an `ObjectDisposedException` with `ErrorSource` equal to `Receive`, dispose the processor and create a new one, outside the error handler. The error keeps coming, so make sure that you replace the processor only once. This also interrupts the sessions that still work. A message whose complete failed comes back after that, so without [the guard](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-session-lock-lost-order-dotnet.html#guard) its side effect is applied again. According to the issue, stopping and starting the same processor does not help. One user there [confirms that replacing it works](https://github.com/Azure/azure-sdk-for-net/issues/63538#issuecomment-6607095172). I did not test this one.

## Case 2: default renewal: all in order

With the default `MaxAutoLockRenewalDuration` of 5 minutes (the test asserts that value on a fresh options object), the same 8 s handler is fine. m1 had `DeliveryCount` 1 and completed after 8.5 to 8.6 s, then m2 and m3 followed in order. No lock-lost event and no errors.

Excerpts from the test:

```
var options = new ServiceBusSessionProcessorOptions();
Assert.Equal(TimeSpan.FromMinutes(5), options.MaxAutoLockRenewalDuration);  // the default, untouched
...
Assert.Equal(Bodies, s.Commits);
Assert.Empty(s.LockLost);
Assert.Empty(s.Errors);
```

So the default protected this 8 s handler. The danger is in turning it off, or in holding a session for longer than it allows.

## Case 3: no auto-renewal, two processors: order breaks

Now run two processors on the same queue, both with renewal off. Processor A starts and takes the session. B starts one second later. Timeline from the run:

- A loses the session lock at about 5.1 s.
- B acquires the session at about 5.1 s and processes m1 (`DeliveryCount` 2), m2 and m3, all done by about 6.1 s.
- A is still inside its first m1. It finishes at 8 s, and its complete throws `ObjectDisposedException`.

The side effects, in the order they happened: **m1, m2, m3, m1**. m1 was applied twice, and the stale m1 landed after m3. If m1 was "set the address" and m3 was "change the address again", your data now holds the old address.

```
Assert.Equal(new[] { "m1", "m2", "m3", "m1" }, s.Commits);    // m1 twice, the second time after m3: order broken
```

Nothing was wrong with the broker here. It did what it promises: it gave the session to B once A's lock was gone. A was told: `SessionLockLostAsync` fired at about 5.1 s. But the tests' handler does not react to the event, so A kept working and went on to apply its side effect.

Why case 1 stalls and case 3 does not: A's own receive loop is dead (`ObjectDisposedException`), while the broker hands the session to another receiver. In case 3 that receiver is B. What happens to A afterwards was not tested. On 7.20.2 the side effects came in the same wrong order, m1, m2, m3, m1, in all three runs. So the bug explains the stall, not the broken order.

## Case 4: a sequence guard in the handler drops the stale message

The broker cannot stop a slow handler from finishing its work, so the handler has to protect the side effect. The test keeps the last applied sequence number per session. `seq` is a per-session counter the sender stamps in `ApplicationProperties["seq"]`. Do not use the broker's `message.SequenceNumber` for this: it is not a gap-free per-session counter.

```
lock (gate)
{
    // Check and write happen under one lock: in production, one conditional update.
    if (guard && seq <= lastSeq) effect = $"skipped duplicate (seq {seq}, last applied {lastSeq})";
    else if (guard && seq > lastSeq + 1) throw new InvalidOperationException($"gap: seq {seq} after {lastSeq}; abandon, do not skip");
    else { lastSeq = seq; Commits.Enqueue(body); effect = "applied"; }
}
```

The throw makes the processor abandon the message. That is enough for this test, but not for production; see the next section.

With the guard on, the same two-processor run ended with m1, m2, m3 applied exactly once and in order. A's stale m1 was skipped, and its complete still threw `ObjectDisposedException`, which is fine: the message was already completed by B.

```
Assert.Equal(Bodies, s.Commits);                              // each message applied once, in order
Assert.StartsWith("skipped", a1.SideEffect);                   // the stale first delivery of m1 was recognised and dropped
Assert.Equal("ObjectDisposedException", a1.Complete);
```

### What production code needs on top of this

The test uses an in-memory lock and a counter, so treat it as the shape of the fix, not as production code.

- **Store the last applied number with the side effect, in the same transaction.** The check and the write must be atomic, for example one conditional `UPDATE ... WHERE last_seq = @expected`. Otherwise A's stale m1 and B's redelivered m1 can both pass. If no row was updated, read `last_seq` to see whether it was a duplicate or a gap. A new session needs its row first.
- **Skip (and complete) only duplicates**, where `seq` is at most the last applied.
- **On a gap**, where `seq` is more than last + 1, never skip, or a message is silently lost. Alert, and park the later messages of that session, for example by deferring them and storing their `SequenceNumber` (a deferred message can only be fetched by that number), until someone has dealt with the missing one. Only abandoning is not enough: [the same message is served again](https://learn.microsoft.com/en-us/azure/service-bus-messaging/message-sessions) until `MaxDeliveryCount` dead-letters it, and the next one meets the same gap. This is from the docs, not tested here.

## Case 5: a plain session receiver cannot renew a lost lock

Without the processor, with a `ServiceBusSessionReceiver`, I received m1, waited 6 s (the 5 s lock plus one), and then tried to settle it. Both `CompleteMessageAsync` and `RenewSessionLockAsync` threw `ObjectDisposedException`. The receiver was closed (observed) once the lock expired, so you cannot renew a lock that is already gone. A new receiver got the session back with m1 first, `DeliveryCount` 2.

```
var ex = await Assert.ThrowsAnyAsync<Exception>(() => receiver.CompleteMessageAsync(m1));
var renew = await Assert.ThrowsAnyAsync<Exception>(() => receiver.RenewSessionLockAsync());
Assert.IsType<ObjectDisposedException>(ex);
Assert.IsType<ObjectDisposedException>(renew);
```

## The exception depends on the SDK version

All of this ran on the emulator. On 7.21.0 the error was `ObjectDisposedException` every time. On 7.20.2 the same calls threw a `ServiceBusException` instead; on the complete its `Reason` was `SessionLockLost`. I did not test real Azure. Catch both. The test file does this in its complete call:

```
try { await args.CompleteMessageAsync(args.Message); complete = "ok"; }
catch (ServiceBusException e) { complete = $"ServiceBusException Reason={e.Reason}"; }
catch (Exception e) { complete = e.GetType().Name; }
```

Microsoft says [the emulator is for local development and testing only](https://learn.microsoft.com/azure/service-bus-messaging/overview-emulator), so do not read the timings above as a statement about the cloud service.

## What to do

- **Keep `MaxAutoLockRenewalDuration` longer than you hold one session.** The default is 5 minutes. For a session processor that time starts when it accepts the session and does not start again for each message ([source of 7.21.0](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Messaging.ServiceBus_7.21.0/sdk/servicebus/Azure.Messaging.ServiceBus/src/Processor/SessionReceiverManager.cs); not tested here). So a busy session with many short messages can outlast it. `Timeout.InfiniteTimeSpan` is allowed, but then a handler that hangs keeps its session locked, so give the handler its own timeout. Do not set it to zero.
- **Assume you can lose the lock even with renewal on.** Microsoft's [troubleshooting guide](https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-troubleshooting-guide#message-or-session-lock-is-lost-before-lock-expiration-time) says a short network failure or the 10-minute idle timeout can detach the link, and then the lock is lost before its time is up. I did not test that. Case 3 shows what can follow.
- **Make the handler idempotent and order-aware.** Store a per-session sequence or version in the same transaction as the side effect. Skip only duplicates; on a gap, alert and park the session.
- **Stop work when the lock is lost, but do not count on hearing it in time.** Use the `SessionLockLostAsync` event to stop before side effects. The tests' handler does not do this. After a dropped connection the event can come late: an SDK maintainer says the processor [does not know that the lock is gone](https://github.com/Azure/azure-sdk-for-net/issues/49057#issuecomment-2749222682) until its next network operation, such as a renewal. Meanwhile another receiver can already have the message. So the event saves work, and the guard protects the data. Do not rely on `args.CancellationToken` alone: in case 1 the lock was lost at about 5 s and the token was still not cancelled at 8 s, in all three runs on 7.20.2 and in all three on 7.21.0.
- **Handle both exception types** when you complete a message: `ServiceBusException` (check `Reason`) and `ObjectDisposedException`. A failed complete after the side effect means the message may come back, so the idempotent handler is what makes that safe.
- **Log `SessionLockLostAsync` and watch `ProcessErrorAsync`.** In case 1 these two, and one failed complete, were the only signs of a stalled session. The SDK's remarks on `MaxAutoLockRenewalDuration` say renewal can go on briefly after a message completes and cause a few false `SessionLockLost` exceptions, so a lock-lost error in `ProcessErrorAsync` is a reason to look, not proof of a duplicate.
- **Alert on a session that stops moving.** A queue with messages and nobody completing them is the outside view of case 1. That test handles one session at a time. With more (the default of `MaxConcurrentSessions` is 8), users in the SDK issue saw only some of the slots get stuck while the others kept working. So on 7.21.0, also alert on repeated `ObjectDisposedException` with `ErrorSource` `Receive`.

## Checklist

- [ ]  `MaxAutoLockRenewalDuration` is longer than one session is held, and not zero.
- [ ]  Handlers store a per-session sequence or version with the side effect and skip stale or repeated messages.
- [ ]  Complete handles both `ServiceBusException` and `ObjectDisposedException`.
- [ ]  `SessionLockLostAsync` and `ProcessErrorAsync` are logged.
- [ ]  Session processors do not run on SDK 7.21.0, or a stuck one is replaced.
- [ ]  Something alerts when messages wait in a session queue and none are completed, and when `ProcessErrorAsync` keeps getting `ObjectDisposedException`.

## Test it yourself

The tests are in [`ServiceBusSessionLockLostTests.cs`](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/AzureServiceBus.Tests/ServiceBusSessionLockLostTests.cs). You need the .NET 10 SDK and Docker. The file starts the emulator 2.0.1 through Testcontainers.ServiceBus (the emulator container also starts SQL Server) and uses Azure.Messaging.ServiceBus 7.21.0. Running it accepts the emulator license on your behalf. The five tests, in the order of the cases above:

- `Handler_slower_than_session_lock_without_renewal`
- `Handler_slower_than_session_lock_with_default_renewal`
- `Two_processors_compete_for_the_session_after_lock_loss`
- `Ordered_idempotent_guard_under_lock_loss`
- `Plain_session_receiver_complete_after_lock_expiry`

Each test prints its timeline, but the output shows only with `dotnet test tests/AzureServiceBus.Tests --filter "FullyQualifiedName~ServiceBusSessionLockLost" --logger "console;verbosity=detailed"`. On 7.21.0 all five passed in every run, more than 40 in all. On 7.20.2 the four tests that lose a lock fail, because they assert the 7.21.0 behaviour; the 7.20.2 results above come from the printed timelines.

Related: [Azure Service Bus peek-lock with a slow handler](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html). All the checks in one place: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
