# Confluent.Kafka ProduceAsync when the broker freezes: a NotPersisted timeout that was persisted, and a duplicate without idempotence

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with a Kafka Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html
- Summary: With a frozen broker, ProduceAsync failed with Local_MsgTimedOut and NotPersisted, yet the message was in the topic. Treat a timeout as unknown, not as failed.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a Kafka Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaFrozenBrokerTests.cs)

Your outbox relay, or any code that produces to Kafka after a database commit, gets a failed `ProduceAsync`. Is the message in the topic or not?

**After `Local_MsgTimedOut` or a cancel you cannot know, whatever the status says.** I froze a Kafka broker, called `ProduceAsync` once, let the broker continue, and counted the copies in the topic:

| What ProduceAsync did | Was the message in the topic? |
|---|---|
| Still pending after 120 s (default timeout) | Yes, twice without idempotence, once with it |
| `ProduceException`, `Local_MsgTimedOut`, `NotPersisted` | Yes, once |
| `TaskCanceledException` from the token | Yes, once |

So treat a timeout, a cancel, or any error you do not know to be permanent as *unknown*: keep the row unpublished, send it again with the same message id, and make consumers [idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). A permanent error, such as a message that is too large, is different: sending it again fails again, so [park it after a few tries](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html).

Also set `EnableIdempotence = true`: it is off by default in Confluent.Kafka 2.x, and in this test it was the difference between one copy and two after a long freeze. More under [what to do](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html#do).

The doubt is fine for an outbox relay, which is at-least-once anyway. It is not fine for code that marks a message as failed and moves on ([strategy 1](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html)), or that alerts someone to "resend it by hand". Without an outbox there is no row to send again: if the process stops before a retry succeeds, the event can be lost. [Save it in the same transaction](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) first.

**Is the broker down, and do you get no exception at all?** That is by design: the producer keeps trying until `MessageTimeoutMs` has passed, [even if all brokers are down](https://github.com/confluentinc/confluent-kafka-dotnet/issues/1025), and the default is 5 minutes. Then `ProduceAsync` fails with [the same `Local_MsgTimedOut`](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#error-local-time-out). A separate test agreed: with no broker to connect to, the call failed after 300 seconds, in 5 of 5 runs. The message was not stored, also not when the broker started later.

## The test: a broker frozen with docker pause

The test runs Confluent.Kafka 2.16.0 on .NET 10 against a real Kafka broker (the `confluentinc/cp-kafka:7.7.1` image, one broker, a topic with one partition). Each test gets its own broker.

- The producer sends one message first, so its connection and metadata are in place, as in a running service.
- `docker pause` freezes the broker: the TCP connection stays open and nothing answers, as in a hung VM or a network partition.
- During the freeze the test calls `ProduceAsync` once. Then it unpauses the broker and reads the topic from the beginning with a new consumer group, counting copies of that message by key.

Three variants:

- **Default timeout:** no `MessageTimeoutMs` set, with idempotence off (the default) and on. The test waits 120 seconds before it unpauses.
- **10-second timeout:** `MessageTimeoutMs = 10000`, with idempotence off and on.
- **Cancellation token:** default settings, and a `CancellationToken` that fires after 5 seconds.

[The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaFrozenBrokerTests.cs) is in reliable-orders. Each variant ran three or four times with the same outcomes, and the timings varied by at most 0.1 s. The native librdkafka version, logged by the test, was 2.16.0. (In one run a test failed before it started, because the new broker could not create the topic yet; that step is now retried.) The test asserts these outcomes, so it fails if a new version behaves differently.

### The defaults, from the docs

From [librdkafka's CONFIGURATION.md](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md), which Confluent.Kafka uses underneath:

- `message.timeout.ms` (alias `delivery.timeout.ms`): default 300000, that is 5 minutes. "This is the maximum time librdkafka may use to deliver a message (including retries)." In `ProducerConfig`, `MessageTimeoutMs` is `null` unless you set it, so this default applies.
- `socket.timeout.ms`: default 60000. "Default timeout for network requests."
- `message.send.max.retries` (alias `retries`): default 2147483647.
- `enable.idempotence`: default `false`.

## Default timeout: still waiting after 120 seconds, and two copies in the topic

```
idempotence off (default)
  after 120.0 s frozen:  ProduceAsync still pending
  after unpause:         completed 1.0 s later, Status=Persisted, offset 2
  copies in the topic:   2, at offsets 1 and 2

idempotence on
  after 120.0 s frozen:  ProduceAsync still pending
  after unpause:         completed 0.9 to 1.0 s later, Status=Persisted, offset 1
  copies in the topic:   1, at offset 1
```

**ProduceAsync does not return during the freeze.** With the default 5-minute message timeout, it was still pending after 120 seconds. A relay that awaits it holds whatever it holds (a transaction, row locks, a pooled connection) for that long.

**Without idempotence, the message was written twice.** librdkafka's log shows the start of it:

```
60.0 s  Timed out ProduceRequest in flight (after 60016ms, timeout #0)
70.0 s  ApiVersionRequest failed: Local: Timed out ...
70.0 s  1/1 brokers are down
        (a reconnect attempt times out every 10 s until the unpause)
```

After 60 seconds (`socket.timeout.ms`) librdkafka timed out the produce request that was in flight. It then tried to reconnect (`socket.max.fails` defaults to 1, so one timeout fails the connection) and kept the message for a retry, because the message itself had not timed out yet. After the unpause, the topic held the message twice, at offsets 1 and 2, and `ProduceAsync` reported offset 2.

My reading of that, which the test cannot prove because the two copies are identical: the frozen broker's socket still held the first request, the broker processed it when it resumed, and librdkafka's retry on the new connection wrote the second copy.

**With `EnableIdempotence = true`, there was one copy**, and `ProduceAsync` returned its real offset. Idempotent producers number their messages, so the broker can drop the retry as a duplicate. Without idempotence it has no way to recognise it.

## Local_MsgTimedOut after a 10-second timeout: "NotPersisted", but the message is in the topic

```
idempotence off
  ProduceAsync:         threw ProduceException after 11.0 s
                        Error.Code=Local_MsgTimedOut, IsFatal=False
                        DeliveryResult.Status=NotPersisted
  copies in the topic:  1, at offset 1

idempotence on
  ProduceAsync:         threw ProduceException after 10.9 to 11.0 s
                        Error.Code=Local_MsgTimedOut, IsFatal=False
                        DeliveryResult.Status=NotPersisted
  copies in the topic:  1, at offset 1
```

The delivery result said `NotPersisted`. Yet after the unpause, the message was in the topic, with idempotence on and off, in every run.

### The status contradicts the documentation

Confluent.Kafka's `PersistenceStatus` (mirroring librdkafka) defines `NotPersisted` as a message that "was never transmitted to the broker, or failed with an error indicating it was not written to the log", where retrying "risks ordering, but not duplication". `PossiblyPersisted` is for a message "transmitted to broker, but no acknowledgement was received". That second case is what happened here, and [librdkafka's manual](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#message-timeout-considerations) says a message that times out in flight gets that status.

librdkafka's own debug log agrees. With `Debug = "msg,protocol"`, the 10-second case logged:

```
11.0 s REQTMOUT: Timed out ProduceRequest in flight (after 10963ms)
11.0 s MSGSET:   MessageSet with 1 message(s) ... encountered error: Local: Timed out (actions Retry,MsgPossiblyPersisted)
11.0 s TIMEOUT:  timed out 0+1 message(s) ...: message.timeout.ms exceeded
```

So internally the message was marked as possibly persisted, and then expired because `message.timeout.ms` had passed. Yet the delivery report the application received said `NotPersisted`. I have not traced where the status is lost. It looks like a librdkafka bug in this path, at least in 2.16.0; I reported it as [issue 5735](https://github.com/confluentinc/librdkafka/issues/5735), which is open on 23 December 2026. Either way, a relay that reads `NotPersisted` after a timeout as "safe to record as never sent" can be wrong.

### Why 11 seconds, and one copy without idempotence

CONFIGURATION.md says produce requests use the lesser of `socket.timeout.ms` and the remaining `message.timeout.ms`. So the request timed out when the message did, there was no internal retry, and idempotence had nothing to deduplicate.

In both variants, the same producer worked again after the unpause: a new message produced afterwards completed as `Persisted`. The idempotent producer did not end in a fatal error.

## Cancellation token: the task is cancelled, the message is not

```
token 5 s, default settings
  ProduceAsync:                   threw TaskCanceledException after 5.0 s
  messages still pending in the producer: 1 (right after the cancellation)
  copies in the topic:            1, at offset 1
```

The token cancelled the returned task after 5 seconds. The message stayed in librdkafka's queue (`Flush(TimeSpan.Zero)` returned 1) and was delivered when the broker came back.

That matches the source. The XML doc of the `cancellationToken` parameter in [IProducer.cs](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/IProducer.cs) says it is "A cancellation token to observe whilst waiting the returned task to complete." In [Producer.cs](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Producer.cs), the token is only wired to the task:

```
if (cancellationToken.CanBeCanceled)
{
    handler.CancellationTokenRegistration
        = cancellationToken.Register(() => handler.TrySetCanceled());
}
```

Nothing removes the message from librdkafka's queue. Cancelling stops your wait, not the delivery. The same pattern showed up with [MassTransit on a frozen RabbitMQ](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html): a cancelled publish was still delivered.

## What to do

- **Set `EnableIdempotence = true`.** It requires `acks=all` (already librdkafka's default), at most 5 requests in flight and retries enabled; conflicting settings fail at startup. It only deduplicates librdkafka's internal retries, not the ones your own code makes. After a rare [fatal error](https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html#fatal), your code must create a new producer.
- **Set `MessageTimeoutMs` to what your caller can wait.** The default is 5 minutes. A relay that holds a database transaction or a lease should fail sooner, for example in 10 to 30 seconds, and try again. The trade-off: this turns librdkafka's internal retries, which idempotence deduplicates, into retries by your code, which it cannot. If nothing waits for the result, follow librdkafka's manual, which [recommends a large value](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#message-timeout-considerations) to have fewer timeouts. Consumers must deduplicate either way.
- **A transactional producer with `read_committed` consumers** is the other way to handle the timeout. It is a bigger change, and a relay that crashes after the Kafka commit but before it marks the row still sends the message twice.
- **Treat `Local_MsgTimedOut` (even with status `NotPersisted`) and cancellation as "maybe delivered".** Decide on the error code, not on the status, and send the message again with the same id, before any later message with the same key. Otherwise it can land [behind newer ones](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#the-producer-a-retry-can-land-after-a-later), also with idempotence on.
- **Do not count these as message failures.** They are broker-level failures. In a retry-then-park relay, counting them parks healthy messages. Do count permanent errors, or one message that is too large blocks the relay.
- **Do not rely on the token to stop a send.** Use it only to stop waiting, and expect that the message may still arrive. On shutdown it may also be lost: [messages still in the producer are dropped](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#termination) when it is disposed without a successful `Flush`. A relay that cancels and sends again on every pass can queue one more copy each time; let `MessageTimeoutMs` end the send instead.
- **Alert on the age of the oldest unpublished row.** During the freeze, the only signals were librdkafka log lines and an "all brokers down" error callback.

## What this test does not cover

- One broker, one partition, one version pair (Confluent.Kafka 2.16.0, cp-kafka 7.7.1), and default broker settings. A cluster with replicas and `acks=all` can behave differently, for example when the leader moves during the outage.
- The broker was frozen and then resumed. If it never comes back, or comes back with its data lost, a message that timed out may or may not exist. A relay's retry covers both.
- Only a frozen broker. In a separate test with a 10-second timeout, 5 runs per case, the status was `NotPersisted` every time. It was right when the broker was already down before the call. It was wrong when the broker was healthy but its answers got lost on the network: the message was already in the topic when the call failed. I did not test a broker that stops while a request is on its way.
- Each test produced a single message during the freeze. With many messages in flight, batching and ordering add more cases. With idempotence off, retries can also reorder messages, as CONFIGURATION.md notes.
- I did not test the default timeout running out on a frozen broker: the test unpaused after 120 seconds, well before the 5-minute default.

## Related cases

- Follow-up: [50 messages in flight during a 70-second freeze: duplicates and reordering without idempotence](https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html).
- The HTTP version of "a timeout does not mean it failed": [HttpClient AddStandardResilienceHandler and POST](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html), measured.
- More: [the Kafka .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html), [linger.ms in an outbox relay](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
