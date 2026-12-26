# Redis Streams consumer groups in .NET: a crashed consumer's message never comes back on its own, and one slower than the claim's min-idle-time is processed twice

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with a Redis Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html
- Summary: A crashed consumer's message stays pending until your code claims it with XAUTOCLAIM. A handler slower than min-idle-time can have its message run twice.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a Redis Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RedisStreams.Tests/RedisStreamsConsumerGroupTests.cs)

A consumer in a Redis Streams consumer group reads a message, charges the card, and dies before `XACK`. Does the next consumer get that message? And what about a consumer that is not dead, just slow?

- **[Crashed](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html#crash): nobody gets the message until your code claims it.** Other consumers reading with `>` never see it. [`XAUTOCLAIM`](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html#claim) got it back, and the card was charged twice.
- **[Slow](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html#slow): the claim takes the message while the first consumer still works on it.** Both do the work at the same time, and the slow one's `XACK` can still return 1.
- **[Poison](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html#poison): a message that always fails is claimed forever.** There is no delivery limit and no dead-letter.

So you need three things: a claim loop with a min-idle-time above your slowest handler, a dead-letter step of your own, and a handler that is safe to run twice. [What to do](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html#todo) has the details.

I measured this on Redis 8.12.2 (the official `redis:8.12.2-alpine` image) with StackExchange.Redis 3.5.15. It differs from the brokers you may know. RabbitMQ [puts an unacked message back](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html) when the consumer's channel closes. With Azure Service Bus, the [lock expires](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html) and the message comes back. Redis Streams does neither by itself.

## The results

A, B and C are consumers. The PEL (Pending Entries List) is the group's list of messages that were read but not acked.

| Case | What happened | Delivery count (`XPENDING`) | Side effects | `XACK` returned |
|---|---|---|---|---|
| Crash before `XACK`, B reads with `>` | B got **0** messages in about 30 reads. The message sat in A's PEL until C claimed it at **3090 to 3097 ms** (min-idle-time 3000 ms) | 1, then 2 after the claim | 2 | C: 1 |
| Poison message, 25 claims | Claimed every 199 to 223 ms (min-idle-time 200 ms). No limit, no dead-letter stream, still in the stream and the PEL | 2, 3, 4 ... **26** | 26 | not called in the 25 rounds (1 in the dead-letter step) |
| Slow consumer, claimer acks first | C claimed it at 1025 to 1029 ms while A was still working | 2 | **2, overlapping** | C: 1, A: **0** |
| Slow consumer, original acks first | C claimed it at 1035 ms. A acked at 3005 to 3012 ms while C still owned it | 2 | **2, overlapping** | A: **1**, C: 0 |
| Slow consumer renews with `XCLAIM ... JUSTID` every 300 ms | C never claimed it in 30 calls | 1, just before `XACK` | 1 | A: 1 |
| Restart as `A`, read with `>` | 0 entries | 1 | Not counted in this test |  |
| Restart as `A`, read with `0` | Got the unacked message back, every time it read with `0` | 2, then 3 |  |  |

## What to do

- **Run a claim loop.** Without `XAUTOCLAIM`, `XCLAIM` or the `CLAIM` option in the next point, a crashed consumer's messages stay in its PEL until that same consumer name reads them again. In the test, the claim came as soon as the min-idle-time had passed, plus the polling interval. `XAUTOCLAIM` needs Redis 6.2.
- **On Redis 8.4 or later you do not need a separate loop.** Pass `claimMinIdleTime` to `StreamReadGroupAsync`, and the same read returns new messages and the ones a crashed consumer left behind, with their delivery count. I [checked that too](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html#poison). You still need the dead-letter step and an idempotent handler.
- **Pick the min-idle-time from your slowest handler, not your average one.** With a min-idle-time of 1 second, a 3-second handler lost its message at about 1 second, every time.
- **Count the whole batch.** The idle clock of every message in a batch starts when the batch is read, not when its handler starts. In a small check outside the test, a consumer read 5 messages at once and worked 400 ms on each: with a min-idle-time of 1 second, the last 3 ran twice. Read fewer at a time, or multiply.
- **Build your own dead-letter step.** Redis has none. Read the count with `XPENDING` for that ID after the claim, treat `int.MinValue` as "over the limit" in StackExchange.Redis, and do the copy and the `XACK` in one transaction. (Redis does not roll back, and on a cluster both keys need the same hash tag.) [The code is below](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html#poison). See also [retries, backoff and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).
- **Trim the stream, but only what is acked.** `XACK` does not delete the entry, so the stream keeps growing, and a plain `MAXLEN` also removes messages nobody has handled yet. Since Redis 8.2, `XTRIM` and `XADD` have an `ACKED` option that removes only entries that every group has read and acked ([docs](https://redis.io/docs/latest/commands/xadd/)); in StackExchange.Redis it is `StreamTrimMode.Acknowledged`. In a check with ten entries and two groups, `MAXLEN 2` deleted two pending messages and one unread one; with `ACKED` all pending and unread ones stayed. But a group that nobody reads any more then blocks all trimming. Delete it with `XGROUP DESTROY`, after you have checked that you do not need its pending and unread messages: the next trim can remove them. `XINFO GROUPS` shows both, as `pending` and `lag`. In a test a group had 0 pending and 6 unread messages, and the trim after the destroy removed 4 of them.
- **Make the side effects idempotent.** After a crash the side effect ran again, and in the two slow-consumer cases without renewal, both consumers ran it at the same time. The order changes too: while a message waits for its claim, other consumers handle later ones. See [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).
- **Do not trust `XACK` returning 1** as proof that you still owned the message. A slow consumer got 1 while another consumer had it. A 0 means the message was no longer pending, usually because someone else already acked it.
- **If you renew claims during long work, do it carefully.** It kept the claimer away in the test, but it has [catches](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html#renew).
- **Create the group at `0`.** Without a position, `StreamCreateConsumerGroupAsync` starts at `$`: the group never gets the messages that were already in the stream, and no claim finds them. In a separate test, a group created without a position got 0 of 3 such messages, and with `0` all 3, in 3 of 3 runs each. With `0`, a new group also gets old messages that are still in the stream.
- **Use stable consumer names** and read with `0` on start-up, so a restarted consumer finishes its own pending messages first. Never let two running processes share a name, not even during a rolling deploy: a read with `0` also returns the messages that the other process is still working on (from the Redis source, not tested).
- **Never delete a consumer that has pending messages.** `XGROUP DELCONSUMER` removes its PEL too: the docs say those messages "will become unclaimable" ([XGROUP DELCONSUMER](https://redis.io/docs/latest/commands/xgroup-delconsumer/)). Claim them first.
- **Watch the PEL.** `XPENDING` shows each pending message's owner, idle time and delivery count. A growing count or a large idle time means messages are read but not acked. For messages that nobody has read yet, watch `lag` in [`XINFO GROUPS`](https://redis.io/docs/latest/commands/xinfo-groups/) (Redis 7.0 or later, `StreamGroupInfo.Lag` in StackExchange.Redis). Do not treat a null as 0: it is null after unread messages were trimmed or deleted, or when the group was created at an ID in the middle of the stream, until the group has read the last message (from the docs, not tested).
- **Use StackExchange.Redis 3.6.0 or later.** From 3.0.7 up to 3.5.15, the version I tested, a connection could stop sending for good, and every command on it then timed out ([release notes](https://github.com/StackExchange/StackExchange.Redis/releases/tag/3.6.0); I did not see it, and did not test 3.6.0).
- **Check persistence.** The image I tested starts with `appendonly no` and periodic snapshots, so a crash of Redis itself loses everything since the last snapshot. With AOF and the default `appendfsync everysec`, [you can lose about one second](https://redis.io/docs/latest/operate/oss_and_stack/management/persistence/).
- **Keep the Redis server's clock steady.** Idle time is measured with the server's wall clock, so a forward jump makes pending messages look older and lets the claim loop take them early.

### The recovery loop, as a starting point

This loop only takes over messages that others left behind. New messages still need their own loop, with `XREADGROUP` and `>`. This is not the tested code of the numbered sections. I ran it in a separate check with a good, a bad and another good message: both good ones were handled once, and the bad one 4 times before it went to `orders:dead`. A Redis outage throws out of `StreamAutoClaimAsync` and ends the loop, so the host has to start it again. If a database or API that the handler needs is down, good messages also reach the limit and go to `orders:dead`: pause the loop during such an outage, or put them back afterwards.

The loop also ignores `r.DeletedIds`. Those are messages that were trimmed or deleted while they were still pending. Since Redis 7.0, `XAUTOCLAIM` [removes them from the PEL](https://redis.io/docs/latest/commands/xautoclaim/) and returns only their IDs, so nobody can process them any more. Log them and check them by hand: the work may be done, half done or not done at all (from the docs, not tested).

```csharp
const int maxDeliveries = 5;
RedisValue cursor = "0-0";
while (!ct.IsCancellationRequested)
{
    // one at a time: a claimed message's idle clock starts now, also while it waits its turn
    var r = await db.StreamAutoClaimAsync("orders", "g", consumer, (long)minIdle.TotalMilliseconds, cursor, count: 1);
    cursor = r.NextStartId;                        // the next call continues here; "0-0" starts over
    foreach (var entry in r.ClaimedEntries)
    {
        try
        {
            var info = await db.StreamPendingMessagesAsync("orders", "g", 1, consumer, minId: entry.Id, maxId: entry.Id);
            if (info.Length == 0) continue;        // acked or claimed by another consumer meanwhile
            var deliveries = info[0].DeliveryCount;
            if (deliveries > maxDeliveries || deliveries == int.MinValue)
            {
                var tx = db.CreateTransaction();
                _ = tx.StreamAddAsync("orders:dead", [.. entry.Values,
                    new NameValueEntry("source-id", entry.Id), new NameValueEntry("deliveries", deliveries)]);
                _ = tx.StreamAcknowledgeAsync("orders", "g", entry.Id);
                await tx.ExecuteAsync();
                continue;
            }
            await handle(entry, ct);               // idempotent; give it a timeout shorter than minIdle
            await db.StreamAcknowledgeAsync("orders", "g", entry.Id);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Console.WriteLine($"{entry.Id} failed: {e.Message}"); // no ack: it is claimed again after minIdle
        }
    }
    if (cursor == "0-0") await Task.Delay(pause, ct);
}
```

## 1. A crashed consumer's message is not redelivered with `>`

After A crashed, B read with `>` about 30 times. It got nothing. The message was not "new" any more, so `>` skips it. `XPENDING` showed it owned by A, delivered once, with the idle time going up: 1029 ms, then 2057 ms (1033 ms and 2065 ms in the other run).

A's connection was closed. That made no difference. The PEL entry belongs to the consumer name `A` in the group, not to a connection. If nothing claims it, the docs say it stays "pending forever".

The crash test, as the test prints it (one run):

```
A read 1797480219984-0 with >, did its side effect and crashed before XACK at 1 ms
At 1030 ms: owner=A deliveries=1 idle=1029 ms; B got 0 from 11 reads with >
At 2058 ms: owner=A deliveries=1 idle=2057 ms; B got 0 from 21 reads with >
C claimed 1797480219984-0 at 3090 ms after 31 XAUTOCLAIM calls (min-idle-time 3000 ms); 30 calls returned nothing
After the claim: owner=C deliveries=2 idle=0 ms
Consumers: A pending=0; B pending=0; C pending=1
C did the side effect, XACK returned 1; PEL empty; B with > afterwards got 0
Side effects in total: 2 (A at 1 ms, C at 3095 ms)
Clock check CrashBeforeAck_StaysInPel_UntilXAutoClaim: Redis server clock moved 3099 ms, Stopwatch 3099 ms (attempt 1)
```

## 2. `XAUTOCLAIM` gets it back, right after the min-idle-time

The recovery worker C called `XAUTOCLAIM` every 100 ms with a min-idle-time of 3000 ms. The first 30 calls returned nothing. The 31st, at 3090 to 3097 ms, returned the message.

After the claim, `XPENDING` showed C as the owner, delivery count 2, idle 0 ms. C did the side effect and called `XACK`, which returned 1. The PEL was empty after that. The side effect ran twice: once in A before the crash, once in C. That is at-least-once delivery, as expected.

For your own code, start from [the recovery loop above](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html#loop). It also pages through the PEL and survives a handler that fails.

## 3. A poison message is claimed forever, and there is no dead-letter

For the poison message, three workers took turns: claim, side effect, crash. After each claim the delivery count went up by one: 2, 3, 4, up to 26 after 25 claims. Nothing stopped it. After 26 side effects, the message was still in the stream (length 1) and in the PEL, owned by the last worker. The only key in the database was the stream itself. Redis created no dead-letter stream.

It was also fast. With a 200 ms min-idle-time, the 25 claims took 5247 to 5306 ms. The time between claims was 199 to 223 ms. (The test measures when each `XAUTOCLAIM` call returned, so the gaps include client-side jitter; Redis compares idle time on its own clock.)

### A dead-letter step by hand

Redis counts the deliveries; moving the message away is up to you. The test claims it, reads the delivery count with `XPENDING`, and past a limit copies the entry to another stream and acks it with `XACK`, in one `MULTI`/`EXEC`. This is adapted from the test, which has one message. The limit of 26 only fits the test; choose a lower one:

```
const int maxDeliveries = 26;

var deliveries = (await db.StreamPendingMessagesAsync("orders", "g", 1, RedisValue.Null,
    minId: entry.Id, maxId: entry.Id)).Single().DeliveryCount;
// StackExchange.Redis reports XNACK FATAL's LLONG_MAX as int.MinValue (seen in a separate check)
if (deliveries > maxDeliveries || deliveries == int.MinValue)
{
    var tx = db.CreateTransaction();
    _ = tx.StreamAddAsync("orders:dead", [.. entry.Values,
        new NameValueEntry("source-id", entry.Id), new NameValueEntry("deliveries", deliveries)]);
    _ = tx.StreamAcknowledgeAsync("orders", "g", entry.Id);
    await tx.ExecuteAsync();
    return; // no side effect
}
```

That worked: `XACK` returned 1, the PEL was empty, and `orders:dead` had one entry with `order=poison-1`, the source ID and `deliveries=27`. It was 27 because the claim that found it also counted as a delivery. The side effect count stayed at 26.

Between the claim and the `MULTI`/`EXEC`, another consumer could claim the message too. Here that is harmless, because the copy and the ack happen together; at worst the message is copied to the dead-letter stream twice, or acked by one consumer while another still holds it. But if the message was acked before the `XPENDING` call, nothing is pending and `Single()` throws. [The recovery loop](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html#loop) checks for that.

### Why the code checks `int.MinValue`

`XNACK ... FATAL` sets the delivery count to the highest possible value, but `StreamPendingMessageInfo.DeliveryCount` is an `int`. In StackExchange.Redis 3.5.15, `ParseStreamDeliveryCount` in [ResultProcessor.cs](https://github.com/seredis/StackExchange.Redis/blob/3.5.15/src/StackExchange.Redis/ResultProcessor.cs) turns a delivery count of `long.MaxValue` into `int.MinValue` ("If the server reports max (i.e. FATAL), use int.MinValue as a similarly obviously bad value"). So a plain `deliveries > maxDeliveries` check would never fire for a message that a consumer marked as FATAL. The test does not use `XNACK`; a small check outside it returned `int.MinValue`.

### Where to read the delivery count

`XAUTOCLAIM` returns the entries but not their delivery counts, so the code needs an extra `XPENDING` call. (The StackExchange.Redis `StreamAutoClaimResult` has `NextStartId`, `ClaimedEntries` and `DeletedIds`, nothing more.) Since Redis 8.4, `XREADGROUP` has a `CLAIM` option whose reply includes, for each claimed entry, the "number of times this entry was previously delivered", the previous delivery count ([XREADGROUP](https://redis.io/docs/latest/commands/xreadgroup/), "The CLAIM option").

In StackExchange.Redis 3.5.15 this option is the `claimMinIdleTime` parameter of `StreamReadGroupAsync`, and the count is `DeliveryCount` on the entry. In a separate check (3 runs), one loop with `>` and a `claimMinIdleTime` of 3 seconds got new messages at once and the message of a killed consumer after 3.0 seconds; without the option it never got that one. The count is 0 for a new message and one lower than `XPENDING` shows after a claim. A slow consumer loses its message in the same way as with `XAUTOCLAIM`.

## 4. A slow consumer loses its message while it works, and its `XACK` may still return 1

This is the one to be careful with. Redis has no idea whether a consumer is dead or just slow. "Idle" only means "no one has claimed or re-read this message for a while". It is not a heartbeat.

A read the message and worked for 3 seconds. C, with a min-idle-time of 1 second, claimed it at 1025 to 1035 ms. From then on, both were doing the side effect at the same time, in both runs of both cases. Then the acks:

- **When C finished first** (500 ms of work), C's `XACK` at 1529 to 1532 ms returned 1, and A's later `XACK` at 2998 to 3006 ms returned 0. A could at least see that something was off.
- **When A finished first**, A's `XACK` at 3005 to 3012 ms returned **1**, even though C owned the message at that point. Just before it, `XPENDING` showed `owner=C deliveries=2`; the test asserts that. The PEL was empty right after. C was still working, and its `XACK` at 4043 ms returned 0.

So `XACK` does not check who owns the message: it acks by group and ID, which is what the command's signature suggests. A return value of 1 does not mean "you were still the owner", and a 0 only tells the consumer that acks last.

## 5. A slow consumer can renew its claim, with care

A pattern that kept C away: every 300 ms during its work, A ran `XCLAIM` on its own message, to itself, with a min-idle-time of 0 and `JUSTID`:

```
await db.StreamClaimIdsOnlyAsync("orders", "g", "A", minIdleTimeInMs: 0, messageIds: [id]);
```

This is a community technique, not something the redis.io docs present. It uses two things they do document: claiming resets the idle time, and with `JUSTID` "the retry counter is not incremented" ([XCLAIM](https://redis.io/docs/latest/commands/xclaim/)). In the test, C called `XAUTOCLAIM` 30 times and never got the message. A renewed 10 times. Just before its `XACK`, `XPENDING` showed `owner=A deliveries=1`. Then A acked at 3016 to 3025 ms and got 1. One side effect.

It has catches the test did not exercise:

- **A renewal cannot tell you that you lost the message.** With a min-idle-time of 0, `XCLAIM` succeeds even if another consumer owns the message by then: it simply takes it back, and both keep working. To notice, check the owner first with `XPENDING` for that ID (still racy: a claim can land between the check and the `XCLAIM`), or do the check and the `XCLAIM` in one Lua script, so they run atomically.
- **A hung handler is renewed forever.** If the renew loop runs beside a handler that never finishes, the claim loop never gets that message. Put a hard timeout on the work itself, and stop renewing when it fires.
- **It costs a write** per in-flight message per renewal interval.
- **A late renewal** gives the claim loop its chance. Renew well inside the min-idle-time.

## 6. A restarted consumer must read with `0` first

A read two messages, acked the first and crashed. A new connection, using the same consumer name `A`:

- with `>`: 0 entries. The unacked message is not new.
- with `0`: the unacked message. `XPENDING` showed delivery count 2. Reading with `0` again returned it again, with count 3.
- a different name, `A2`, with `0`: 0 entries. The history is per consumer name.

After `XACK` (returned 1), reading with `0` returned nothing. This is the loop the `XREADGROUP` docs suggest: on start, read from `0`, then from the last ID you got, until it is empty, and then switch to `>`. Reading from `0` each time never ends if one message keeps failing. It only works if the consumer comes back with the same name. A consumer named after a pod or a random GUID never comes back, so its messages wait for a claim.

Note that reading the history also counts as a delivery. A consumer that keeps crashing on start-up and re-reads with `0` drives the count up, the same as claims do. So check the delivery count here too, or one message that kills the process does so at every start.

## What the docs say

- A message read with `XREADGROUP` goes into the group's PEL: "the server will *remember* that a given message was delivered to you" and it stays there until `XACK` ([XREADGROUP](https://redis.io/docs/latest/commands/xreadgroup/)).
- The ID `>` means "only messages that were never delivered to any other consumer". Any other ID, like `0`, returns "entries that are pending for the consumer sending the command" (same page).
- Nobody takes a pending message back for you: "A consumer has to inspect the list of pending messages, and will have to claim specific messages using a special command, otherwise the server will leave the messages pending forever and assigned to the old consumer." ([Redis Streams introduction](https://redis.io/docs/latest/develop/data-types/streams/), "Recovering from permanent failures")
- `XAUTOCLAIM` transfers "messages pending for more than `min-idle-time` milliseconds", "claiming a message resets its idle time", and it "also increments the attempted deliveries count for that message, unless the `JUSTID` option has been specified" ([XAUTOCLAIM](https://redis.io/docs/latest/commands/xautoclaim/)). `XCLAIM` says the same ([XCLAIM](https://redis.io/docs/latest/commands/xclaim/)).
- Dead letters are your job: "once the deliveries counter reaches a given large number that you chose, it is probably wiser to put such messages in another stream and send a notification to the system administrator. This is basically the way that Redis Streams implements the *dead letter* concept." (streams introduction, "Claiming and the delivery counter")
- `XACK` "returns the number of messages successfully acknowledged. Certain message IDs may no longer be part of the PEL (for example because they have already been acknowledged), and XACK will not count them" ([XACK](https://redis.io/docs/latest/commands/xack/)). The page takes a group and IDs, not a consumer name.

## The setup

One Redis container, one stream, one consumer group `g` created at `0`. A "side effect" is a counter in the test with a start and end time. A crash is: the consumer reads on its own connection, does the side effect, and the connection is disposed without `XACK`. Four tests:

- **Crash before `XACK`.** Consumer A reads one message with `>` and crashes. Consumer B reads with `>` every 100 ms. A recovery worker C runs `XAUTOCLAIM` with a min-idle-time of 3 seconds every 100 ms. Every second the test reads `XPENDING`.
- **A poison message.** Every consumer that gets it crashes. Three workers take turns claiming it with `XAUTOCLAIM` (min-idle-time 200 ms), 25 rounds. Then a hand-made dead-letter step.
- **A slow consumer.** A is alive and works for 3 seconds. C runs `XAUTOCLAIM` with a min-idle-time of 1 second every 100 ms. Three cases: C works 500 ms and acks first; C works 3 seconds, so A acks first; or A renews its claim every 300 ms.
- **A restart with the same name.** A reads two messages, acks the first, crashes. A new connection reads as `A` again, with `>` and with `0`.

All six cases ran twice with the final version of [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RedisStreams.Tests/RedisStreamsConsumerGroupTests.cs). Every count was the same in both runs, and in three runs of an earlier version of the test. All times come from the test's `Stopwatch`; the ranges cover the two final runs.

### The clock of the test machine

Redis measures idle time with its own wall clock: `ustime()` in [server.c](https://github.com/redis/redis/blob/8.12.2/src/server.c) calls `gettimeofday`, and [t_stream.c](https://github.com/redis/redis/blob/8.12.2/src/t_stream.c) computes idle as "now" minus the delivery time. Docker here runs in a WSL2 VM, and while I watched it for 90 seconds its wall clock jumped forward by 1.2 to 2.7 seconds, three times.

In an earlier run, before the test checked for this, C claimed a message after 309 ms with a min-idle-time of 1000 ms, and in another the renewal case failed. A clock jump is the likely cause, but those runs did not record the server clock, so I cannot prove it. Since then, each timing case compares Redis `TIME` with the `Stopwatch`, and throws the attempt away and runs it again if they differ by more than 100 ms. In the two final runs, no attempt had to be thrown away. The two clocks differed by at most 3 ms.

## What this test does not cover

- One Redis 8.12.2 node, StackExchange.Redis 3.5.15, one message per case. No replicas, no cluster, no persistence settings, no failover.
- Failover and restarts. The streams introduction ("Persistence, replication and message safety") says streams and consumer group state are replicated asynchronously, and "after a failover something can be missing". So after a failover, a message that was acked can be pending again and be processed again, a claim can revert to the old owner, and a message added just before it can be gone. Redis keeps the stream and the PEL in memory: without AOF or RDB persistence, a restart loses both.
- A machine that dies, or a network that drops packets. The "crash" disposed the consumer's connection. In a separate check, a consumer process killed with `SIGKILL` gave the same result in 3 of 3 runs: `>` returned nothing, and `XAUTOCLAIM` got the message about 3 seconds after the kill.
- `XNACK` (Redis 8.8+). `XNACK` lets a consumer release a message for immediate re-delivery, and its `FATAL` mode "sets the delivery counter to the maximum value (LLONG_MAX ...)" for poison messages ([XNACK](https://redis.io/docs/latest/commands/xnack/)). Even that does not move the message anywhere; it is still in the PEL, and the next claim gets it at once. StackExchange.Redis 3.5.15 has `StreamNegativeAcknowledgeAsync` for it.
- Many messages and many consumers, `COUNT` above 1, or `XAUTOCLAIM`'s scan limit (it scans at most 10 times `COUNT` entries per call, per the docs).
- Messages deleted or trimmed while pending ([from the docs, above](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html#loop)).
- A late renewal that takes a message back from another consumer, an owner check before renewing, or a Lua script for it. I described these from the `XCLAIM` docs; the test renewed on time.
- Libraries built on top of Redis Streams that run their own claim loop.

More: [what a RabbitMQ consumer crash redelivers](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html), [Azure Service Bus peek-lock with a slow handler](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html), [retries, backoff and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html) and [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
