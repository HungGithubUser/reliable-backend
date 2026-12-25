# A failing message in a Kafka consumer in .NET: retry in place, pause the partition or use a retry topic, measured

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2027-01-06
- Tested: Measured with KafkaConsumerRetry.Tests
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html
- Summary: Retrying in place held up everything the consumer owns, up to 8 s. A retry topic delayed nothing, but 26 newer events for the key ran first.

Duong Quang Hung · 6 January 2027 · Measured with [KafkaConsumerRetry.Tests](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/KafkaConsumerRetry.Tests)

A Kafka consumer gets a message its handler cannot process right now: the database is failing over, or a downstream API answers 503. The handler will probably succeed in a few seconds. What should the consumer do with the message until then?

**If order matters, retry in place for a few seconds, or pause the partition when the consumer owns several partitions. If every message stands alone, use a retry topic.**

I measured what each choice costs the messages behind the failing one, and whether each key still sees its events in order. One message fails four times with two seconds between attempts, in a stream of one message every 10 ms:

- **[Retry in place](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html#in-place) (sleep in the poll loop):** everything the consumer owns waited, up to 8.0 s. That includes other keys in the same partition and the consumer's other partition. Order kept.
- **[Pause the partition](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html#pause) and keep polling:** the failing partition waited the same 8 s. The consumer's other partition did not: its slowest message took 5 to 9 ms. Order kept.
- **[Retry topic](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html#retry-topic):** nothing waited; the slowest message anywhere took 11 ms. The price is order: 26 newer events for the same key were handled before the one that failed.
- **[Retry topic that parks the key](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html#park):** only the failing key waited, up to 7.7 s. Other keys in the same partition took at most 14 ms. Order kept, but the test version is not safe across restarts.
- **[Retry in place for longer than `max.poll.interval.ms`](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html#max-poll):** the partition moved to the other consumer and the message was handled twice.

Tested with Confluent.Kafka 2.16.0, .NET 10, Kafka from `confluentinc/cp-kafka:7.7.1`, the default assignor and the classic group protocol. Six runs on GitHub's machines; ranges are over those runs. Unless a sentence says otherwise, the numbers are from [KafkaConsumerRetry.Tests](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/KafkaConsumerRetry.Tests).

## The test: one message that fails four times

Testcontainers starts a broker. A topic has three partitions. A producer writes 1500 events, one every 10 ms, for thirty keys in turn (`order-0` to `order-29`). A key always goes to the same partition, and each event carries the next version number for its key and the time it was sent. Two consumers share one group, so one of them owns two partitions and the other owns one.

The handler rejects one message, `order-0` version 5, the first four times it sees it. Every strategy waits two seconds between attempts, so the fifth attempt succeeds about eight seconds after the message was sent (8.0 to 8.1 s in every run).

The test records every call of the handler with its time. For each message sent during those eight seconds, it computes the delay between sending and handling. Before the failure that delay had a median of 5 to 7 ms and a maximum of 6 to 25 ms.

All consumers run with `EnableAutoOffsetStore = false` and call `StoreOffset` when they are done with a message, so the background commit never covers a message that is still being retried. The [librdkafka configuration reference](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) recommends exactly that for long-running processing.

## The numbers

The table covers messages sent while `order-0` version 5 was being retried, by where they were. Each cell gives the longest delay between sending and handling, and then, where messages waited, how many were more than one second late.

|  | Later events for the same key (26) | Other keys, same partition (238–241) | The same consumer's other partition (264–268) | The other consumer's partition (264–267) | Order per key |
|---|---|---|---|---|---|
| Retry in place | 7.7 s; 23 late | **8.0 s**; 208 late | **8.0 s**; 231–232 late | 7–9 ms | kept |
| Pause the partition | 7.7–7.8 s; 23 late | **8.0–8.1 s**; 209–212 late | 5–9 ms | 5–8 ms | kept |
| Retry topic | 5–10 ms | 6–11 ms | 6–9 ms | 6–8 ms | **26 newer events handled first** |
| Retry topic, key parked | 7.7 s; 23 late | 6–14 ms | 7–13 ms | 7–12 ms | kept |

In every run of these four strategies, no message was lost and none was handled twice.

The snippets below are shortened. The code in the test differs slightly: it publishes to the same partition number of the retry topic, and every loop polls with `Consume` and a 50 ms timeout. In a `BackgroundService` on .NET 8 or 9, make `await Task.Yield();` the first line of `ExecuteAsync`: without it, a blocking loop [holds up the start of the host](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html#blocking-before-the-first-await-no-longer-blocks).

### Retry in place: every partition of the consumer waits

```
var result = consumer.Consume(stoppingToken);
while (!TryHandle(result))
    Thread.Sleep(retryDelay);
consumer.StoreOffset(result);
```

This is the shortest code. The partition waits, which is what keeps the order. In production, limit the number of attempts and stop on cancellation; this loop does neither.

What is easy to miss is the third column of the table. A consumer has one poll loop for all of its partitions, so the partition that had nothing to do with the failure waited just as long: 231 or 232 of its messages were more than a second late, and the slowest took 8.0 s. Only the partition owned by the other consumer was untouched.

In this test one consumer had two partitions. A consumer with twenty would hold up all twenty in the same way; I did not measure that.

### Pause the partition and keep polling: only that partition waits

```
var result = consumer.Consume(TimeSpan.FromMilliseconds(50));
if (result is not null && TryHandle(result))
    consumer.StoreOffset(result);
else if (result is not null)
{
    consumer.Pause([result.TopicPartition]);
    held[result.TopicPartition] = (result, dueAt: now + retryDelay);
}
// at the top of every loop: for each held message that is due,
// call the handler again; on success StoreOffset, remove it and Resume the partition
```

The loop keeps calling `Consume`, so the consumer's other partition kept moving: its slowest message took 5 to 9 ms. The paused partition waited as it did with a blocking retry, 8.0 to 8.1 s for the slowest message, and stayed in order.

Three details of `Pause` matter here:

- **Messages the client has already fetched for that partition.** In librdkafka's source, [pausing a partition](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_partition.c#L2048-L2049) saves the "offset of last consumed message+1 as the next message to fetch on resume", and the test fails if `Consume` ever returns a message from a paused partition. It never did. The fetched messages are dropped and fetched again after the resume; [the post on consumer memory](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html) measures that.
- **A crash during the wait.** The held message's offset is not stored until the handler succeeds, so a crash delivers it again.
- **A rebalance during the wait.** In the partitions-revoked handler, drop the held message and call `Resume`: in a separate check on librdkafka's mock broker, a partition that was revoked while paused came back to the same consumer still paused, and delivered nothing until `Resume`. Test your stop as well: with a revoked handler, [`Close()` can hang](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do) when a new instance joins during the last handler.

Because the loop keeps polling, the wait can also be longer than `max.poll.interval.ms` without the consumer being removed from the group. The test does not run that long; it follows from what the setting counts, which is time between calls to `Consume`.

### Retry topic: nothing waits, but the order is lost

```
var result = consumer.Consume(stoppingToken);
if (!TryHandle(result))
    await producer.ProduceAsync(retryTopic, WithFailedAttempts(result.Message, 1));
consumer.StoreOffset(result);
```

A second consumer, in its own group, reads the retry topic. It waits until the message is two seconds old and calls the handler. On failure it publishes the message to the back of the retry topic again, with the attempt count in a header.

Two details from the test matter if you copy this. The retry consumer runs with `AutoOffsetReset.Earliest`: with the default, `Latest`, a new group [skips the messages that are already in the topic](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html). And `WithFailedAttempts` builds a new `Message` without setting its `Timestamp`. If you copy the old timestamp, the wait counts from when the original message was written. After the first retry, or when the consumer is behind, the message is already old enough and the next attempt does not wait. [The retry consumer in C#](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#blocking-retries-keep-the-order-retry-topics-keep) is in the post on retries.

The main consumer waits for the broker's answer to the publish before it stores the offset. If the publish fails, try it again or stop the consumer: storing the offset of any later message in that partition skips the failed one. The producer in the test has `EnableIdempotence = true`. That is not the default, and without it [a producer retry can write a message twice](https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html).

Nothing waited. The slowest of the roughly 790 messages sent during the retries took 11 ms. But the failed event was handled 8.0 s after it was sent, by which time versions 6 to 31 of `order-0` had already been handled.

Whether that matters depends on the handler:

- **Every message stands alone** (send this email, call this webhook): it does not matter.
- **The handler applies state changes:** it does. Version 5 arriving after version 31 either overwrites newer state or has to be recognised and dropped. Dropping it is only correct when a later event replaces an earlier one completely.

### Retry topic that parks the key: only that key waits

```
var result = consumer.Consume(stoppingToken);
if (parked.GetValueOrDefault(result.Message.Key) > 0)
{
    parked.AddOrUpdate(result.Message.Key, 1, (_, n) => n + 1);
    await producer.ProduceAsync(retryTopic, WithFailedAttempts(result.Message, 0));   // follow it, handler not called
}
else if (!TryHandle(result))
{
    parked.AddOrUpdate(result.Message.Key, 1, (_, n) => n + 1);
    await producer.ProduceAsync(retryTopic, WithFailedAttempts(result.Message, 1));
}
consumer.StoreOffset(result);
```

While a key has a message in the retry topic, later messages for that key are sent after it without calling the handler. The retry consumer handles them in the order they arrived and takes one off the key's count each time. It retries a failing message in place, because publishing it to the back again would put it behind its own successors. Every message needs a key here: with a null key, `GetValueOrDefault` throws an `ArgumentNullException` before the offset is stored.

The 26 later events for `order-0` waited, up to 7.7 s, and were handled in order after version 5. The other 238 or 239 messages in the same partition took at most 14 ms.

The result shows that the idea works and what it buys. It does not show an implementation that is safe across restarts. In the test:

- **The parked keys are a dictionary in memory.** After a restart it is empty while the retry topic still holds messages for that key. The main consumer would then handle the key's next event directly, ahead of the parked ones.
- **Everything runs in one process.** The main consumers and the retry consumer share that dictionary. With several instances, the retry consumer for a key can be in a different process from the main consumer that parks it, and after a rebalance the partition's new owner knows nothing about parked keys. A real implementation needs the parked set in a store all instances read, and I have not built or measured that. Confluent describes [one design](https://www.confluent.io/blog/error-handling-patterns-in-kafka/): a separate redirect topic records which messages are parked, and the main application rebuilds its list from that topic after a failure.
- **The retry consumer blocks on a failing message.** A second key that fails in the same retry partition waits behind the first. Only one key fails in the test.

## Retries longer than `max.poll.interval.ms`: the message is handled twice

A consumer that sleeps between attempts must not sleep for too long. According to the configuration reference, `max.poll.interval.ms` is the "maximum allowed time between calls to consume messages", 300000 by default. When it is exceeded, "the consumer is considered failed and the group will rebalance in order to reassign the partitions to another consumer group member".

That limits retrying in place. It also limits both retry consumers in this test, because they sleep in their poll loop too. Pausing the partition avoids it.

The last test makes it happen in seconds: `max.poll.interval.ms=10000`, a dependency that is down for 16 s, and a blocking retry every 2 s. (`session.timeout.ms` is set to 6000 as well, because librdkafka [refuses a configuration](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_conf.c#L4495) where it is larger than `max.poll.interval.ms`.) The same in all six runs:

- The first consumer called the handler 9 times and succeeded at 16.0 s.
- The second consumer was given the partition and first called the handler for the same message 12.8 s after the first consumer's first attempt. It failed twice and succeeded at 16.8 s.
- The message was handled twice. It was the only one of the 1500; none was lost.
- The first consumer learned that it had been removed when it next called `Consume`, which threw `Local_MaxPollExceeded`. By then it had already handled the message.

So blocking retries need a total that stays well under `max.poll.interval.ms`, and the handler has to be [idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) (running it twice has the same effect as once) for the case where it does not. If order matters, also [check a version per key](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#version): the removed consumer does not know that it lost the partition, so its next attempt can overwrite what the new owner wrote for newer events (I did not measure that). I measured the mechanism in more detail, with one slow handler instead of retries, in [the post on max.poll.interval.ms](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html).

## Which one when

- **Failures that clear in seconds, order matters:** retry in place with a small, bounded number of attempts. It is the least code. Accept that every partition of that consumer waits, and keep the total far below `max.poll.interval.ms`.
- **Order matters and a consumer owns many partitions, or the wait can be long:** pause the partition. It stops one failing partition from holding up the others. It costs a dictionary of held messages and handling for a partition that is revoked while paused.
- **Messages that stand alone:** a retry topic. Nothing waits, and the order it gives up was not needed.
- **Order matters per key and one key must not hold up the rest of its partition:** parking the key, with the parked set stored where every instance and every restart can see it. That is a real piece of infrastructure to build and test, so check first whether pausing the partition is good enough.

None of these says what to do with a message that never succeeds. That needs an attempt limit and a dead-letter topic in every variant. **Do not count an outage against that limit.** While the database or the API is down, every message fails, so a fixed number of attempts dead-letters healthy messages: [6 of them in a 20-second outage](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html#f1), in another test. Wait until it is back, with an alert on consumer lag, and pause the partition if that can take minutes. The code is in [retries, backoff and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#give-up).

## What this test does not cover

- One broker on the same machine, two consumers, three partitions, a handler that does nothing but record the call. Six runs. Confluent.Kafka 2.16.0, cp-kafka 7.7.1, .NET 10.
- One failing message with a fixed two-second delay. No backoff, no several retry topics with growing delays, no dead-letter topic, and no second key failing at the same time.
- A rebalance or a restart during the retries, except in the `max.poll.interval.ms` test. A separate test in the project covers a partition that is revoked while paused (`A_partition_that_is_revoked_while_paused_delivers_again_when_it_comes_back`). A parked key whose owner changes is not covered.
- A crash between publishing to the retry topic and storing the offset. The message would then be in the retry topic and be delivered again from the main topic, so the handler would see it twice. Not measured.
- Throughput. The stream is one message every 10 ms; the cost of waiting for the broker on every publish to the retry topic does not show at that rate.
- `group.protocol=consumer` (KIP-848) and the cooperative assignor.

## Checklist

- [ ]  You know which of the four your consumer does today, and whether a retry stalls one key, one partition or every partition the consumer owns.
- [ ]  Blocking retries have a bounded total that stays well under `max.poll.interval.ms`.
- [ ]  Offsets are stored after the message is handled or safely published elsewhere (`EnableAutoOffsetStore = false`).
- [ ]  With a retry topic, the handler is safe when an older event arrives after a newer one for the same key, or the key is parked.
- [ ]  The handler is idempotent: every variant can deliver a message twice after a crash or a rebalance.
- [ ]  A message that keeps failing while its database and APIs work ends in a dead-letter topic after a fixed number of attempts, with an alert. An outage does not use up those attempts.

More: [retries, backoff and dead letters in .NET](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html), [ordering with Kafka in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html), [a slow Kafka handler and max.poll.interval.ms](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html) and [Kafka in .NET, tested: where messages get lost, duplicated or stuck](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
