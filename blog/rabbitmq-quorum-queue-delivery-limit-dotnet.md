# RabbitMQ quorum queue delivery limit in .NET: 21 deliveries, then dropped, and the MassTransit messages it drops without an _error entry

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-23
- Tested: Measured with a RabbitMQ Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html
- Summary: With the default limit of 20 redeliveries, a message without a dead-letter exchange is deleted. On 4.4, nack with requeue did not count and looped.

Duong Quang Hung · 17 December 2026 · Measured with [a RabbitMQ Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/RabbitMqQuorumDeliveryLimitTests.cs)

A consumer takes a message and dies before it acks. The broker puts the message back, and the next consumer takes it and dies too. On a classic queue that can go on forever. On a quorum queue, from RabbitMQ 4.0, a default delivery limit of 20 ends it. I measured where the message goes, on RabbitMQ 4.1.8 and 4.4.2:

- **After 21 deliveries it leaves the queue.** Without a dead-letter exchange it is deleted, and the consumer gets no signal. With one, it lands there with reason `delivery_limit`.
- **`BasicNack` with requeue is the exception.** It counted on 4.1.8. On 4.4.2 it did not, and the message looped until the test stopped it. The docs put the change in 4.3.
- **MassTransit's `_error` queue does not cover this.** It catches exceptions. A MassTransit 8.5.13 consumer that was cut off mid-message lost the message after 21 tries, on 4.1.8.

**What to do:** give every quorum queue a dead-letter exchange, also with MassTransit, and do not use `BasicNack(requeue: true)` as a retry loop. [The full list is below](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html#what-to-do).

## The results

One message, and a consumer that never acks it. [How the test works](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html#setup) is further down.

| Consumer failure | RabbitMQ | Deliveries | Last `x-delivery-count` | Without a DLX | With a DLX |
|---|---|---|---|---|---|
| Closes the channel | 4.1.8, 4.4.2 | **21** in 0.08 to 0.15 s | 20 | Gone, queue empty | In the DLQ, reason `delivery_limit` |
| Aborts the connection | 4.1.8, 4.4.2 | **21** in 0.13 to 0.38 s | 20 | Not tested | In the DLQ, reason `delivery_limit` |
| `BasicReject`, requeue | 4.1.8, 4.4.2 | **21** in 0.04 to 0.08 s | 20 | Not tested | In the DLQ, reason `delivery_limit` |
| `BasicNack`, requeue | 4.1.8 | **21** in 0.04 to 0.06 s | 20 | Not tested | In the DLQ, reason `delivery_limit` |
| `BasicNack`, requeue | 4.4.2 | **60, no end** (stopped by the test at 60, after 0.14 to 0.19 s) | never set | Not tested | Still in the queue, DLQ empty |
| MassTransit consumer throws | 4.1.8 | 1 | never set | Moved by MassTransit to `mt-throws_error` (also a quorum queue) |  |
| MassTransit consumer cut off mid-message | 4.1.8 | **21** in 35 to 46 s | 20 | Gone. No DLX, no `_error` queue, main queue empty |  |

The times run from the start of the consumer (for MassTransit, from the publish) to the last delivery, in three runs that record the time of every delivery.

The `at-most-once` and `at-least-once` dead-letter strategies gave the same result in every run: the message in the DLQ with the same headers. One run, as the test prints it (shortened; the time on the `deliveries` line includes the test's own wait at the end, 2 s for one more delivery or 0.5 s after the nack loop):

```
RabbitMQ 4.4.2, ChannelClose, dead-letter AtMostOnce:
  deliveries: 21 in 2.1 s
  redelivered flags: 20 of 21
  first and last: #1 redelivered=False x-delivery-count=none,
    #2 redelivered=True x-delivery-count=1, #3 ... x-delivery-count=2,
    #19 ... x-delivery-count=18, #20 ... x-delivery-count=19,
    #21 redelivered=True x-delivery-count=20
  ready per passive declare: q-channelclose-atmostonce 0, dlq-channelclose-atmostonce 1
  dead-lettered message: body=poison messageId=poison-1 headers={
    x-death=[{count=1, exchange=, queue=q-channelclose-atmostonce,
      reason=delivery_limit, routing-keys=[q-channelclose-atmostonce], time=...}],
    x-first-death-exchange=, x-first-death-queue=q-channelclose-atmostonce,
    x-first-death-reason=delivery_limit, x-last-death-exchange=,
    x-last-death-queue=q-channelclose-atmostonce, x-last-death-reason=delivery_limit}

RabbitMQ 4.4.2, NackRequeue, dead-letter AtMostOnce:
  deliveries: 60 (test stopped at cap 60) in 0.6 s
  first and last: #1 redelivered=False x-delivery-count=none,
    #2 redelivered=True x-delivery-count=none, ... #60 redelivered=True x-delivery-count=none
  ready per passive declare: q-nackrequeue-atmostonce 1, dlq-nackrequeue-atmostonce 0
  dead-lettered message: empty
```

## 1. The limit is 20 redeliveries: 21 deliveries in total

The first delivery had no `x-delivery-count` header. Each redelivery had one, counting 1, 2, 3 and so on. The 21st delivery had `x-delivery-count = 20`. When that one also failed, the message left the queue. There was no 22nd delivery.

So if your handler does a side effect before it fails, it can do it 21 times.

It was fast. With a consumer that fails at once, all 21 deliveries took 0.04 to 0.38 seconds. The limit is a count, not a time, and by default nothing slows a poison message down.

## 2. Without a dead-letter exchange, the message is just gone

With no `x-dead-letter-exchange`, after the 21st delivery the queue was empty: 0 ready, 0 unacked, on both versions. The consumer saw nothing different on the last delivery, and got no signal afterwards. The [docs](https://www.rabbitmq.com/docs/quorum-queues) say "dropped (removed)", and that is what happened.

Easy to miss: the limit is on by default since 4.0.

## 3. With a dead-letter exchange, it lands there with reason `delivery_limit`

With a dead-letter exchange bound to a classic queue, the message arrived there after the 21st delivery, with the original body and message id. The headers were:

- `x-death`: one entry, `count = 1`, `reason = delivery_limit`, `queue` = the quorum queue, `exchange` empty (it was published to the default exchange), `routing-keys` = the queue name.
- `x-first-death-reason` and `x-last-death-reason`: `delivery_limit`.
- No `x-delivery-count`. If you want to know how many attempts it had, the reason `delivery_limit` plus your queue's limit is all you get.

The `count = 1` in `x-death` is how many times the message was dead-lettered, not how many times it was delivered.

### The two dead-letter strategies differ only when dead-lettering itself fails

The docs describe `at-most-once`, the default, as fit for messages where "it does not matter so much if they are lost in transit between queues". With `at-least-once`, the quorum queue will "retain the dead-lettered messages until they have been acknowledged" by the dead-letter target. Nothing failed in this test, so it did not show that difference.

## 4. A channel close, a connection abort and a reject all count the same

Closing the channel, aborting the connection and `BasicReject` with requeue all gave exactly 21 deliveries and the same headers, on both versions. For the broker, a consumer that dies before it acks and a consumer that rejects with requeue are the same kind of failure.

## 5. `BasicNack` with requeue: counted on 4.1, not counted on 4.4

On RabbitMQ 4.1.8, `BasicNack(requeue: true)` behaved like the others: 21 deliveries, then the DLQ.

On 4.4.2, it did not count at all. The message was delivered 60 times in 0.14 to 0.19 seconds, until the test stopped it at 60. No redelivery had an `x-delivery-count` header. Nothing reached the DLQ, and the message was still in the queue at the end. The [dead-letter queue post](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html) saw the same hot loop on 4.4.2, at 993 deliveries in two seconds.

So the same consumer code ends in the DLQ on 4.1 and loops forever on 4.4. If you rely on the delivery limit to stop a nack loop, upgrading to 4.3 or later removes that safety net. That version comes from [the docs](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html#docs); I did not test 4.2 or 4.3.

`BasicReject(requeue: true)` still counted on 4.4.2, as the docs' table says.

## 6. MassTransit: a throwing consumer never reaches the limit

When the MassTransit consumer threw, it was called once. MassTransit moved the message to `mt-throws_error` and acked the original. Its [error transport filter](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Middleware/ErrorTransportFilter.cs) does that: "In the case of an exception, the message is moved to the destination transport."

So for exceptions, the delivery limit does not matter in MassTransit. Its error queue handles them (and its retry, if you configure one), before the broker sees a failed delivery.

The `_error` queue was a quorum queue too. MassTransit copies the receive queue's arguments to the error queue ([`RabbitMqErrorSettings`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Transports/MassTransit.RabbitMqTransport/RabbitMqTransport/Topology/RabbitMqErrorSettings.cs)), so `x-queue-type: quorum` came along. The receive queue had no other arguments: `SetQuorumQueue()` sets `x-queue-type` and nothing about the delivery limit or a dead-letter exchange.

## 7. MassTransit: a consumer that dies mid-message loses the message after 21 tries

When the connection was closed while the handler was working, the handler returned, but the ack had nowhere to go. MassTransit logged "Consumer Channel Shutdown" at error level, reconnected, and the broker redelivered the message with the next `x-delivery-count`.

After 21 handler calls (the last with `x-delivery-count = 20`), the message was gone. The 21st call came 35 to 46 seconds after the publish, and the last connection close a second or two later. The main queue was empty. There was no `mt-crash_error` queue, because MassTransit never got to move anything there. The receive queue had no dead-letter exchange, so the broker dropped the message.

### Nothing in the log says a message was dropped

MassTransit logged 21 identical "Consumer Channel Shutdown" errors. Nothing marked the 21st as the last one. (The test did not observe faults, so I cannot say whether a fault was published; nothing threw in the handler.)

### Retry does not help; a dead-letter exchange on the receive queue does

MassTransit's retry and redelivery react to exceptions in the consume pipe, and here the handler returned normally and the ack was lost. What does route the message is a dead-letter exchange on the receive queue. For a new queue, MassTransit declares one with `e.BindDeadLetterQueue("my-queue-dlx", "my-queue-dlq")`. I tested it on 4.1.8 and 4.4.2 with a consumer process that was killed on every delivery. After 21 deliveries the message was in the dead-letter queue, with reason `delivery_limit`, in 6 of 6 runs. Without it, the message was gone in 6 of 6 runs. Exceptions still went to `_error`.

**Do not add `BindDeadLetterQueue` to a queue that already exists.** The broker refused the changed argument with `PRECONDITION_FAILED`, and the endpoint did not start. Use a [policy](https://www.rabbitmq.com/docs/policies) there. The `_error` queue copies the receive queue's arguments, so it gets the same dead-letter exchange.

### Which real failures hit the limit, and which don't

- **A message that crashes the process** (out of memory, a stack overflow, a native crash), or a pod that gets killed during long work. MassTransit cannot catch these, so the broker's limit decides.
- **A handler that always runs longer than the [consumer timeout](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html)** differs by version. On 4.1 the timeout closes the channel, which likely counts. From 4.3 the docs say a consumer timeout does not increase the delivery count, so it would loop instead. I tested neither.
- **Repeated [broker restarts](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html)**: not measured. The docs list connection loss as counted but have no row for a broker restart.

## What to do

- **Give every quorum queue a dead-letter exchange.** A [policy](https://www.rabbitmq.com/docs/policies) with `dead-letter-exchange` covers queues you or MassTransit already declared. Only one policy applies to a queue, so if it already has one, add the key to that policy. Changing `x-` arguments on an existing queue fails with `PRECONDITION_FAILED` (see the [dead-letter queue post](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html)). Declare the exchange, its queue and the binding first: if the exchange is missing, dead-lettered messages are [silently dropped](https://www.rabbitmq.com/docs/dlx). I tested the policy on a queue MassTransit had already declared, on 4.1.8 and 4.4.2: the message arrived in the dead-letter queue in 6 of 6 runs, and was lost in 6 of 6 when the exchange did not exist.
- **With MassTransit, do not count on `_error` catching everything.** A consumer that dies or loses its connection before the ack needs that dead-letter exchange on the receive queue.
- **Do not use `BasicNack(requeue: true)` as a retry loop.** On 4.3 and later it is not counted, has no `x-delivery-count` header, and loops without end. Nack or reject with `requeue: false` to dead-letter, or reject with a delayed retry. From 4.3, quorum queues have [one built in](https://www.rabbitmq.com/docs/quorum-queues#delayed-retry), off by default (not tested here). If you must requeue, `BasicReject(requeue: true)` was still counted on 4.4.2.
- **Make side effects idempotent.** A message can run 21 times before the limit stops it. See [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).
- **Remember that a crash returns every unacked message on the channel.** With a prefetch above 1, as in MassTransit's default, the innocent messages in flight with a poison message are counted too, and can reach the limit and be dropped with it. The test used prefetch 1 with one message, so it does not show this.
- **Read `x-delivery-count` in the handler.** It was there on every counted redelivery. A handler can log a warning, or stop trying, when it gets close to the limit. Absent means first delivery, or a redelivery that was not counted. On 4.3 and later, the docs add `x-acquired-count`, which counts every delivery, including nacks, consumer timeouts and partitions; read that too if you want to stop a loop. I did not record it.
- **Consider `at-least-once` dead-lettering** if losing a dead-lettered message matters. It needs `overflow: reject-publish`, so publishers to a full queue are rejected instead of old messages being dropped.
- **Watch the DLQ.** A message there with `x-first-death-reason = delivery_limit` means a consumer kept failing before the ack, not that it threw.
- **Do not trust `rabbitmqctl list_queues` right after.** In one exploratory run, before the final test, it still showed 1 ready message on several quorum queues shortly after the message had been dead-lettered or dropped. A passive declare already showed 0. The final test waits for the two to agree.

## What the docs say, and for which versions

- The default, from 4.0 and still in the 4.4 docs: "Starting with RabbitMQ 4.0, the delivery limit for quorum queues defaults to 20." ([quorum queues guide](https://www.rabbitmq.com/docs/quorum-queues))
- What happens after it: "When a message has been redelivered more times than the limit the message will be dropped (removed) or dead-lettered" if a dead-letter exchange is set.
- What counts changed in 4.3: "Before 4.3, a message requeued using `basic.nack` counted towards the delivery limit. Starting with 4.3, it does not." In the guide's table, `basic.reject` still counts.
- The header: quorum queues expose the count "in the "x-delivery-count" header".
- The dead-letter reason: `delivery_limit`, "the message is returned more times than the limit" ([dead letter exchanges](https://www.rabbitmq.com/docs/dlx)).

## How the test works

One message is published to a quorum queue. A RabbitMQ.Client 7.3 consumer with prefetch 1 takes it and never acks. On every delivery it does one of four things:

- **Closes its channel** (`channel.CloseAsync()`).
- **Aborts its connection** (`connection.AbortAsync()`), then opens a new one.
- **Nacks with `requeue: true`**.
- **Rejects with `requeue: true`**.

The queue has either no dead-letter exchange, a dead-letter exchange with the default strategy (`at-most-once`), or one with `x-dead-letter-strategy: at-least-once` and `x-overflow: reject-publish`, which that strategy needs. The test records the redelivered flag and the `x-delivery-count` header of every delivery. It stops when no delivery comes for 2 seconds, or at 60 deliveries.

Then it checks the queue and the dead-letter queue with a passive declare and `rabbitmqctl list_queues`, and reads the dead-lettered message's headers.

For MassTransit, a receive endpoint is made a quorum queue with `e.SetQuorumQueue()`. No retry is configured. Two consumers:

- one that **throws**;
- one that is **cut off mid-message**: while it is handling the message, the test runs `rabbitmqctl close_all_connections`. Then the handler returns. This stands in for a consumer process that dies or loses its connection before the ack.

Each scenario ran twice with the final version of [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/RabbitMqQuorumDeliveryLimitTests.cs). The delivery counts were the same in both runs.

## What this test does not cover

- One message, one consumer, a single-node broker. RabbitMQ 4.1.8 and 4.4.2, RabbitMQ.Client 7.3, MassTransit 8.5.13. Two runs of the final test, plus two earlier runs with the same delivery counts. The times are from three more runs on 23 December 2026, on a laptop that was running other tests at the same time, with the same counts.
- A network drop. The tests closed the channel, called `AbortAsync` on the connection, or had the broker close the connection. A later test with MassTransit killed the consumer process: 21 deliveries in every run, on 4.1.8 and 4.4.2.
- RabbitMQ 4.2 and 4.3.
- Without a dead-letter exchange, only the channel close was tested on raw RabbitMQ.Client. The other failures were tested with one.
- A failure of the dead-letter step itself, which is where `at-least-once` and `at-most-once` differ.
- A custom `delivery-limit`, a limit of `-1` (the docs say it disables the limit), or a limit set by policy.
- MassTransit with retry, redelivery or an outbox.
- AMQP 1.0 clients and the `modified` outcome, which the docs describe separately.

More: [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html), [retries, backoff and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html), [what a consumer crash redelivers](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html), [the RabbitMQ .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

For exceptions in the handler, see [MassTransit retry and redelivery with a poison message](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html), measured.

Part of the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).

Correction, 23 December 2026: the times first published here included the test's own waits at the end of each case (2 s for one more delivery, 0.5 s after a nack or reject, 15 s in the MassTransit case). They were 2.1 to 2.6 s for 21 deliveries, 0.6 s for the 60 nack redeliveries and 46.7 to 47.6 s for MassTransit. Three new runs that record the time of every delivery gave the values now on the page. No delivery count changed. The title also said the MassTransit message is dropped "without a fault"; the test did not check for a published fault, so the title now says only what it saw: no `_error` entry.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
