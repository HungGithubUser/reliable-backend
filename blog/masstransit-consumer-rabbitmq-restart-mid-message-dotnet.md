# MassTransit consumer, RabbitMQ outage mid-message: if the connection closes before the ack, the handler runs twice

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-27
- Tested: Measured with a RabbitMQ Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html
- Summary: If the connection closes before the ack, RabbitMQ delivers the message again: 2 messages, 4 handler runs. Key the side effect by MessageId.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a RabbitMQ Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/RabbitMqConsumerOutageTests.cs)

A consumer is halfway through a message. It has charged a card, sent an email or written a row. Then the broker goes away. Does the handler run again, and does the side effect happen twice?

**Yes to both, if the connection closes before the message is acked.** The first run finishes, its ack fails (`OperationInterruptedException`, "Channel is already closed"), and RabbitMQ delivers the message again:

- **[Broker restart](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html#restart), or [a freeze longer than the heartbeat allows](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html#heartbeat):** 2 messages, 4 handler runs, 4 side effects. No message was lost.
- **[A 20-second freeze with the default heartbeat](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html#freeze):** no duplicates in this test. The connection survived.
- **A side effect keyed by `MessageId`:** recorded once per message in every scenario.

No retry was configured, so this is not a retry you can switch off, and with two instances the two runs can overlap. When the other instance was idle at the restart, or when only one instance lost its connection, the second run started while the first was still working, in 3 of 3 runs each. [Make the side effect idempotent, and pass the cancellation token into your work](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html#todo).

I tested MassTransit 8.5.13 against a real RabbitMQ 4.1 container, with default settings unless stated. No redelivery policy and no outbox are configured either. The [previous test](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html) looked at the publishing side of the same outages.

## The results

|  | Handler starts | Side effects (plain) | Side effects (by MessageId) | First ack | Queue after settling | Connection | Last handler done |
|---|---|---|---|---|---|---|---|
| Broker restart (10 s) | **4** (2 redelivered) | **4** | 2 | Failed at 8.0 s | 0 ready, 0 unacked | Replaced | 23.6 to 25.1 s |
| Frozen 20 s, default heartbeat | 2 | 2 | 2 | No error, at 8.1 s | 0 ready, 0 unacked | Same one | 8.1 s |
| Frozen 40 s, 5 s heartbeat | **4** (2 redelivered) | **4** | 2 | Failed at 30.0 s | 0 ready, 0 unacked | Replaced | 71.2 to 71.8 s |

Each scenario ran three times, and every run of a scenario gave the same counts. During the work, the queue showed 0 ready and 2 unacked in every run.

## What it means

- **A successful `Consume` does not mean the message is done.** The ack comes after it, and it can fail. The side effect has already happened by then.
- **Duplicates came from the broker, not from a retry.** RabbitMQ requeues unacked messages when a channel or connection closes, and MassTransit simply received them again.
- **The redelivered flag was there, but it does not tell you what happened.** All second runs had `Redelivered = true`. It means "this was delivered before", not "the side effect happened". The first run may have stopped before or after its side effect.
- **Long handlers widen the window.** Anything that closes the channel between the start and the ack (a broker restart, a missed-heartbeat close, a node failover, a [consumer crash](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html)) gives you a second run. Here it was two messages; with the default prefetch it can be 16 or more at once.

## What to do

- **Make the side effect idempotent.** The set keyed by `MessageId` stayed at 2 side effects in every scenario. In a real system that means a unique constraint on a processed-message key, written in the same transaction as the side effect. See [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).
- **MassTransit's EF Core inbox handles this case for some side effects.** Its `InboxState` records the message id and the consumer, and its duplicate detection window defaults to 30 minutes. But it only protects writes in that `DbContext` and the messages the consumer sends. A card charge or an email still runs twice. For those, send the message id as the downstream idempotency key, if the API supports one. Measured: [with the MassTransit EF Core inbox, a redelivery did not run the consumer again, until the duplicate detection window ran out](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html).
- **Pass `context.CancellationToken` into your work.** MassTransit cancels it when the channel closes, so the handler can stop instead of finishing work whose ack will fail. RabbitMQ delivers the message again anyway. In a test with two instances, passing the token gave one side effect per message, and the two runs no longer overlapped, apart from less than 0.1 seconds in 1 of 6 runs. It is not a guarantee: work that ignores the token still overlaps, and if the handler stops after the side effect, that side effect happens twice.
- **Plan for your own deployments too.** When your service stops, MassTransit takes no new messages and [waits for the running handlers](https://masstransit.massient.com/documentation/configuration). The .NET host stops waiting after `HostOptions.ShutdownTimeout`, 30 seconds by default. Only then does MassTransit [cancel their tokens](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Transports/ConsumerAgent.cs#L160-L188), and a message that was not acked is delivered again. So set `ShutdownTimeout` above your slowest handler, and on Kubernetes [the pod's grace period above that](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html#kubernetes-can-kill-the-pod-before-shutdowntimeout). To cancel handlers earlier, set `MassTransitHostOptions.ConsumerStopTimeout` to a shorter time. Do that only if they pass the token on: after the cancel, MassTransit [does not ack the message](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Transports/MassTransit.RabbitMqTransport/RabbitMqTransport/RabbitMqReceiveLockContext.cs), even if the handler still finishes. I [measured both timeouts](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html#stopping).
- **Do not treat `Redelivered` as "skip this".** Save your own record, with a unique key, in the same transaction as your database change. If you commit it earlier and the handler then stops, the redelivery finds it and skips work that was never done. Reading the record first is not enough: with two instances, the second run can start while the first is still working (measured, with a 30-second handler). The unique key then stops the second one. Treat that as "already done": insert with `on conflict do nothing` and skip the work if no row was added. An exception that leaves the consumer sends the message to `_error`, although its work is done.
- **Watch the signs.** In this test, these were the signs that work would be repeated: an error-level "Consumer Channel Shutdown" (logged at ack time, after the side effect); a "Connection Failed" warning (restart); and a receive fault in an `IReceiveObserver`. None of them can undo the side effect. They tell you a duplicate is coming.

### What `MessageId` covers

- **The same** across a broker redelivery like this one, and across resends from MassTransit's outbox.
- **Not the same** across a new `Publish` of the same thing, for example when a client retries a request. For that, use a business key. It can also change when [MassTransit itself retries a publish](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html#twice), unless the publisher sets the id.
- **Null** unless the producer sets the AMQP message id, as a GUID; MassTransit producers do.
- With several consumers of one message, key by message id and consumer.

### When your own service stops

In a separate test I stopped the host during a handler, with `ShutdownTimeout` at 4 seconds and `PrefetchCount` at 1:

- A 1.5-second handler finished and its message was acked.
- A 6-second handler had its token cancelled after 4 seconds, and its message was handled again on the next start (the test closed the leftover connection, as the end of the process would).
- With `ConsumerStopTimeout` at 1 second, a handler that ignored the token finished after 2.5 seconds, but its message was not acked and was handled again.

No stopping host started the next message in the queue.

## The setup

Two messages, A and B, are published. The consumer:

1. records that it started, and whether the message was flagged as redelivered;
2. works for 8 or 30 seconds (a `Task.Delay` that ignores the cancellation token, like code that is busy in a call that does not take one);
3. records a side effect, twice: once in a plain list, and once in a set keyed by `MessageId`, which stands in for an idempotent write;
4. returns.

Both messages start at the same time. MassTransit's default prefetch is the larger of 16 and twice the processor count, and with no concurrency limit set, that is also how many messages it runs at once. While both handlers are working, one of three outages happens:

- **Broker restart:** `rabbitmqctl stop_app`, then `start_app` 10 seconds later. All connections are closed. The handler works for 8 seconds.
- **Broker frozen for 20 seconds:** `docker pause`, then unpause. The TCP connection stays open and nothing answers. Default heartbeat (the connection's negotiated timeout was 60 seconds). The handler works for 8 seconds, so it finishes and acks during the freeze.
- **Broker frozen for 40 seconds, 5-second heartbeat:** `h.Heartbeat(5)` on the host (negotiated timeout: 5 seconds). The handler works for 30 seconds, so the client has time to give up on the connection before the handler acks.

Observers record whether `Consume` returned or threw, and whether the whole receive, including the ack, succeeded. `rabbitmqctl list_queues` shows the queue during the work, after things settle, and after the bus stops. `rabbitmqctl list_connections`, before and after, shows whether the connection was replaced.

The numbers here come from three runs per scenario of [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/RabbitMqConsumerOutageTests.cs). I have since made its waits less sensitive to a busy computer. That version passed five of five runs, some with longer times. The restart and the 20-second freeze also ran three times with an earlier version, without the queue checks, with the same results. One heartbeat run, as the test prints it (shortened):

```
BrokerFrozenFor40sWith5sHeartbeat (work 30 s):
  handler starts:        4 [A, B, B redelivered, A redelivered]
  side effects (plain):  4 [B, A, B, A]
  side effects (by id):  2
  timeline:              A started@0.0s; B started@0.0s; broker frozen@1.2s;
                         B side effect (token cancelled)@30.0s; A side effect (token cancelled)@30.0s;
                         receive fault@30.0s; receive fault@30.0s; broker unfrozen@41.2s;
                         B started (redelivered)@41.2s; A started (redelivered)@41.2s;
                         B side effect@71.2s; A side effect@71.2s; ack ok@71.2s; ack ok@71.2s
  queues during work:    Slow  true  0  2
  queues after settle:   Slow  true  0  0
  connections before:    172.17.0.1:44192 to 172.17.0.4:5672  5  1797467018469
  connections after:     172.17.0.1:41958 to 172.17.0.4:5672  5  1797467059706
  connection log:        Debug Channel Shutdown: ... Concurrent Peak: 2, 0-En...@15.3s
                         Error Consumer Channel Shutdown: ... (OperationInterruptedException)@30.0s (x2)
                         Debug Connect: ...@31.0s; Debug Connected: ...@41.2s
```

## 1. A restart: the handler finishes, the ack fails, the message runs again

1. **The channel closes.** `stop_app` had returned by 1.7 to 2.5 seconds after the publish. MassTransit logged the channel shutdown at debug level at about the same moment (1.7 to 2.4 s, reply code 320, the broker closing the connection).
2. **The handler does not notice.** It finished at 8.0 seconds and wrote its side effect. `Consume` returned normally.
3. **The ack fails.** MassTransit acks only after the consumer has finished. The ack failed with `OperationInterruptedException`, code 491, "Channel is already closed". The exception says "initiated by Peer", but no frame came from the broker. It is MassTransit's own check, before it sends the ack, that the channel is already closed. At the same moment MassTransit logged "Consumer Channel Shutdown" at error level, once per message. That is after the side effect had happened. A second later it logged a "Connection Failed" warning while the broker was down.
4. **The messages come back.** MassTransit declares durable queues (`list_queues` showed `durable = true`) and publishes persistent messages by default. The queue and its two unacked messages came back with `start_app` (done by 13.3 to 14.1 s). MassTransit reconnected on a new connection and received both messages again at 15.6 to 17.1 seconds, with the redelivered flag set.
5. **The handler runs a second time from the start.** The work itself was done in 8 seconds. It was done again, and the last copy finished 23.6 to 25.1 seconds after the publish. Afterwards, the queue was empty: 0 ready, 0 unacked.

With a non-durable queue, or with transient messages in a durable classic queue, the restart loses the messages. I tested this separately with five messages, one at a time. The handler that was running finished; the other four messages were never handled, in 3 of 3 runs for both. A quorum queue kept the transient messages, and all five were handled. RabbitMQ 4.4.2 also lost the transient messages in the classic queue and kept them in the quorum queue. It refused to declare the non-durable queue at all, so the endpoint did not start.

### The token is cancelled when the channel closes

The `ConsumeContext`'s token had been cancelled by the time the work finished. The handler was not checking it. In MassTransit's [source](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Transports/MassTransit.RabbitMqTransport/RabbitMqTransport/RabbitMqBasicConsumer.cs), the channel shutdown handler cancels it (`TrySetConsumeCanceled()`). In a small check outside the test, a handler that passed the token to its work stopped before `stop_app` had even returned, and before its side effect. The message was redelivered, the side effect ran once, and nothing went to an `_error` queue.

### A long handler holds up reconnecting

MassTransit tried to reconnect only after the handlers in flight had returned, at 9.0 seconds after work that ended at 8.0, and in the heartbeat case at 31.0 seconds although the connection closed at 15.3. [The source](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Transports/ConsumerAgent.cs) agrees: the old consumer waits for every running handler before it stops, with no time limit by default. So one handler that hangs can keep the whole endpoint from consuming after a broker restart. That is a second reason to pass the token.

Before 8.5.13, reconnecting can also hang without a slow handler. In [a separate test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/StuckReconnectTests.cs), one reconnect was accepted, stayed open and was never answered. 8.5.12 was still not consuming after 75 seconds (5 of 5 runs). In longer local runs, 8.5.10 and 8.5.12 were still not consuming 10 minutes after the broker was reachable again (3 of 3 each). 8.5.13, with [the fix in RabbitMQ.Client 7.3.0](https://github.com/rabbitmq/rabbitmq-dotnet-client/pull/2104), recovered in every run, so upgrade. That does not help when a handler hangs: see [the next part](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html#hung-handler).

The stuck bus reported `Degraded`, and an ASP.NET Core health endpoint answers 200 for that by default. Until you upgrade, alert when `Degraded` lasts for minutes, then restart the service. Do not use this check as a Kubernetes liveness probe: a long broker outage would restart every pod.

### A handler that never ends can stop the other endpoints too

A user [reported](https://github.com/MassTransit/MassTransit/discussions/6253) this for 8.5.13. In [my test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/HungConsumerReconnectTests.cs), one bus has two endpoints, and the handler of one hangs and ignores its token. Then the broker closes all connections, or restarts. This is what the other endpoint did in the next 120 seconds:

| Version and fault | Back within 4 s | Back after 20 to 30 s | Not back |
|---|---|---|---|
| 8.5.12, connections closed | 19 of 25 | 2 | **4** |
| 8.5.12, broker restart | 15 of 25 | 4 | **6** |
| 8.5.13, connections closed | 0 of 10 | 4 | **6** |
| 8.5.13, broker restart | 0 of 10 | 8 | **2** |

So 8.5.12 often came back faster here. But in 9 of its 10 failed runs, the other endpoint still had no consumer 60 seconds after the hanging handler had ended. On 8.5.13, both endpoints were back about a second after the handler ended, in all 8 failed runs. Until then it can last: in one longer run, 8.5.13 was not back after 15 minutes. The endpoint with the hanging handler never had a consumer while the handler hung, on either version.

**The bus reported `Healthy` in every run**, so also alert on a queue with 0 consumers. What helped on 8.5.13, when the connections were closed (10 runs each):

- **Pass the token into the work:** both endpoints were consuming again after about a second.
- **Give the slow consumer its own bus:** the other endpoint was back after about a second. The slow one still had no consumer.
- **Stop waiting after a limit,** if the work cannot take a token: with `await work.WaitAsync(TimeSpan.FromSeconds(20))`, the other endpoint was back 19 to 26 seconds after the fault. The work itself goes on, so it can overlap with the second run. The timeout is an exception: without a retry policy, a run that reaches the limit on a working connection ends in the `_error` queue (not measured here).

Half of the 8.5.13 runs used RabbitMQ.Client 7.3.0 and half 7.3.1, with the same counts. I did not test v9, which needs a license. The maintainer wrote in the same thread that 9.3.1 should address this.

## 2. Frozen for 20 seconds, default heartbeat: no duplicates in this test

The broker was frozen 1.5 to 1.9 seconds after the publish. Both handlers finished at 8.1 seconds, and both acks completed without an error at the same moment, while the broker was still frozen. Nothing was logged. Nothing was redelivered after the unfreeze.

A consumer ack in AMQP 0-9-1 has no reply from the broker. RabbitMQ.Client 7 puts the frame on an in-memory channel, and a write loop flushes it to the socket. So "ack OK" at 8.1 seconds only means the client queued the ack. It does not mean the broker had it.

The queue check is what shows the broker processed it. After the unfreeze, the queue had 0 ready and 0 unacked. A lost ack would have left the message there, as unacked or back as ready. `list_connections` showed the same connection before and after: the 60-second heartbeat timeout did not expire during a 20-second freeze.

## 3. Frozen for 40 seconds, 5-second heartbeat: the same duplicates as a restart

This is the case where the heartbeat matters. RabbitMQ's docs say a peer is considered unreachable after two missed heartbeats. In RabbitMQ.Client 7.3.0 (the version MassTransit.RabbitMQ 8.5.13 brings in), the missed-heartbeat check runs once per heartbeat interval, and the client closes the connection when the missed count goes above 2. With a 5-second heartbeat that is about 10 to 15 seconds after the broker stops answering.

In the test, the broker was frozen at 1.2 to 1.8 seconds. MassTransit logged the channel shutdown at 15.3 seconds in all three runs, 13.5 to 14.1 seconds into the freeze, with reply code 0. That matches the client closing the connection itself: on missed heartbeats RabbitMQ.Client closes with initiator Library, code 0, "End of stream".

From there it went like the restart:

- The handlers finished at 30.0 seconds and wrote their side effects. The token was cancelled. The acks failed with the same 491 error, and MassTransit logged "Consumer Channel Shutdown" at error level.
- MassTransit started reconnecting at 31.0 seconds. The connection only succeeded when the broker was unfrozen, at 41.2 to 41.8 seconds.
- Both unacked messages were redelivered the moment the new connection opened, with `Redelivered = true`. So once it resumed, the broker had treated the old connection as closed and requeued them.
- The handler ran again for 30 seconds. Four starts, four plain side effects. The last finished at 71.2 to 71.8 seconds. The queue was 0/0 afterwards, on a new connection.

So in this test, a frozen broker gave duplicates when the client gave up on the connection before the handler acked. It gave none when the ack was queued while the connection was still alive.

## What this test does not cover

- One version pair (MassTransit 8.5.13 with RabbitMQ.Client 7.3, RabbitMQ 4.1), classic durable queues, two messages. The results table is for one consumer instance; two instances ran in a separate test with a restart and with one closed connection.
- MassTransit v9. Its [release notes](https://masstransit.massient.com/reference/change-log) list several fixes to RabbitMQ reconnecting and shutdown (9.1 to 9.2.6). Support for v8 [has 31 December 2026 as its end date](https://massient.com/), and v9 needs a license.
- A freeze long enough for the default 60-second heartbeat to expire. Going by the 5-second case, I would expect the same duplicates once the handler outlives the close, but I did not measure it.
- A network partition that drops packets. `docker pause` keeps the TCP connection accepting bytes.
- Retry, redelivery, the transactional outbox or the inbox. A failed ack is not a consumer exception, so I would not expect `UseMessageRetry` to change these numbers. I did not test it.
- RabbitMQ's [consumer timeout](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html) (default 30 minutes). On RabbitMQ 4.1, as tested here, a delivery not acked in time makes the broker close the channel, and every unacked delivery on that channel goes back to the queue. From 4.3 the timeout applies only to quorum queues and cancels the consumer first. With a prefetch above 1, which is MassTransit's default, the broker [can still close the channel](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html#prefetch-above-1) (measured on 4.4 with RabbitMQ.Client). Where it applies, a handler that runs that long gets the same second run.
- Quorum queues. Since RabbitMQ 4.0 they have a default delivery limit of 20. A message redelivered more often than that is dropped, or dead-lettered if a dead-letter exchange is set. Connection loss counts towards it, so a message cut off again and again can reach it; I measured that in [the quorum delivery-limit test](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html) (21 deliveries, then dropped). A broker restart counts as well. If a restart is the last failure, [a classic dead-letter queue can lose the message](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html#what-to-do).

More: [the RabbitMQ .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Part of the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
