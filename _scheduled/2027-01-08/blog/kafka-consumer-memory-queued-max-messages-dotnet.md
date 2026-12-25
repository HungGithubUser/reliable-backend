# Kafka consumer memory in .NET: why the pod grows on a backlog, and what queued.max.messages.kbytes costs, measured

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2027-01-08
- Tested: Measured with KafkaConsumerMemory.Tests
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html
- Summary: With default settings and 1,000-byte messages, a Confluent.Kafka consumer queued 65 MB outside the managed heap. What lowering the limits costs.

Duong Quang Hung · 8 January 2027 · Measured with [KafkaConsumerMemory.Tests](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/KafkaConsumerMemory.Tests)

A .NET service with a Confluent.Kafka consumer runs for weeks at a steady memory level. Then it has a backlog to work off: it was down for an hour, or it starts with a new group at the beginning of a large topic. The pod's memory climbs, sometimes until Kubernetes kills it with `OOMKilled`, and after the restart the same backlog is waiting. The managed heap, in the meantime, looks small. Where is the memory?

**It is in librdkafka, the native client under Confluent.Kafka.** It fetches messages ahead of the handler and keeps them in a queue outside the managed heap until `Consume` returns them. While the consumer keeps up, that queue is nearly empty. When the handler is slower than the fetching, it fills to its limit. With the default settings and messages of 1 KB or more, count on about 100 MB for each consumer instance that is behind.

It looks like a memory leak, but a full queue stops growing at its limit. [How to tell the two apart](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html#leak) is below.

To use less, lower `queued.max.messages.kbytes`, and with a fast handler lower `fetch.queue.backoff.ms` too; [the settings are below](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html#settings). What I measured:

- **Defaults, 1,000-byte messages, a handler that takes 5 ms:** the queue held 65.0 to 65.2 MB and the process grew by 96 to 97 MB. The managed heap peaked at 3.1 to 3.3 MB.
- **[The limit is per consumer, not per partition](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html#per-consumer):** three consumers in one process held 189.8 MB and the process grew by 275 to 279 MB.
- **[Small messages cost more than their size](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html#overhead):** 100-byte messages stopped at a different limit, `queued.min.messages`. The queue then held 10.0 to 11.2 MB of payload, and the process grew by 49 to 54 MB.
- **[`queued.max.messages.kbytes=4096`](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html#lower)** brought the growth down to 14 to 17 MB. A handler that takes no time then read 12.7 to 39.7 MB/s instead of 280 to 300 MB/s, until [`fetch.queue.backoff.ms`](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html#backoff) was lowered as well (240 to 256 MB/s at 10 ms).
- **[`Pause` drops the queue](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html#pause):** the memory came back, and after `Resume` the same 65 MB was fetched from the broker a second time.

Tested with Confluent.Kafka 2.16.0 (librdkafka 2.16.0), .NET 10 in the Linux SDK container (x64, glibc), one broker from `confluentinc/cp-kafka:7.7.1`. The settings are librdkafka's, so this is about Confluent.Kafka 2.x; the 4.x prerelease is built on a different client. Eight runs on one machine; ranges are over those runs, except for two control rows in the table on lowering the limit, which were added for the last three. On 25 December 2026 I repeated the cases with larger fetches 25 times or more on GitHub's machines. Two of them can end much higher or lower than in the eight runs, and the text says where. MB means 1024 × 1024 bytes. All numbers are from [KafkaConsumerMemory.Tests](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/KafkaConsumerMemory.Tests).

## The test: a slow handler on a full topic

Testcontainers starts a broker. A producer fills two topics with three partitions each before any consumer starts: one with 80,000 messages of 1,000 random bytes per partition (229 MB), one with 250,000 messages of 100 random bytes per partition (72 MB).

Each measurement then starts a consumer in **a process of its own**, so that its memory is not mixed with the producer's or the broker's. That process assigns itself the partitions from the first offset, calls `Consume` in a loop, and sleeps 5 ms per message as its handler. Twice a second it records three things:

- the process's resident memory (`VmRSS` from `/proc/self/status`), which is close to what a container's memory limit is compared with (the cgroup also counts page cache and kernel memory);
- the managed heap (`GC.GetTotalMemory`);
- librdkafka's own count of the queue, `fetchq_cnt` and `fetchq_size` from its [statistics](https://github.com/confluentinc/librdkafka/blob/v2.16.0/STATISTICS.md).

The process's memory just before it starts consuming, with the runtime loaded and the client connected, was 57 to 60 MB in every run. "Grew by" below is the highest sample minus that baseline. Every run also checks that each partition's offsets arrive in order without a gap or a repeat. They always did.

## With the defaults, one consumer queued 65 MB and the process grew by 96 to 97 MB

Two settings in the [librdkafka configuration reference](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) stop the fetching:

- `queued.max.messages.kbytes`, 65536 by default, is the "maximum number of kilobytes of queued pre-fetched messages in the local consumer queue".
- `queued.min.messages`, 100000 by default, is the "minimum number of messages per topic+partition librdkafka tries to maintain in the local consumer queue".

Whichever is reached first stops the fetching: the kilobyte limit "has higher priority".

| Consumer, defaults unless stated | Queued at the peak | Process grew by | Managed heap, peak |
|---|---|---|---|
| 1,000-byte messages, 3 partitions | 65.0–65.2 MB (68,208–68,338 messages) | **96–97 MB** | 3.1–3.3 MB |
| 1,000-byte messages, 1 partition | 63.2–63.3 MB | 94–95 MB | 3.1–3.3 MB |
| 3 consumers in one process, 1 partition each | 189.8 MB | **275–279 MB** | 8.6 MB |
| 100-byte messages, 3 partitions | 11.2 MB (117,543–117,861 messages) | 54 MB | 1.7 MB |
| 100-byte messages, 1 partition | 10.0–10.4 MB (104,990–108,700 messages) | 49–51 MB | 1.7 MB |
| `max.partition.fetch.bytes` = 16 MB, 3 partitions | 105.6 MB (75.3 MB in 1 of 26 later runs) | **152–153 MB** (111 MB in that run) | 3.3 MB |

Each consumer was watched for ten seconds, in which its handler got through fewer than 1,900 messages per consumer instance. The peak is the highest of the samples.

### The limit is per consumer, not per partition

The reference says that with the high-level consumer the kilobyte limit "applies to the single consumer queue, regardless of the number of partitions". The first two rows agree: 63 to 65 MB with one partition and with three.

The third row is the other side of that. Every consumer instance has its own queue, so a process with three consumers held three times as much. A service that reads five topics with five consumer instances can hold five of these queues at the same moment, if all five are behind.

For `queued.min.messages` the reference says "per topic+partition", and that is not what I measured. With 100-byte messages the queue stopped at 105,000 to 109,000 messages with one partition and about 118,000 with three, not at 300,000. In this version, both limits acted on the consumer's one queue. It matches the source, where [the two checks](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_fetcher.c#L3763-L3778) sit next to each other and read the same queue.

### Each queued message costs about 400 to 500 bytes on top of its size

`fetchq_size` counts the bytes of the message values, [not the keys or headers](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_op.c#L1005-L1007). The test messages had neither: 68,323 messages of 1,000 bytes are the 65.2 MB in the first row. The process grew by about one and a half times that. Dividing the difference by the number of queued messages gives 463 to 518 bytes per message for the 1,000-byte rows and 387 to 401 bytes for the two 100-byte rows.

So a 100-byte message occupied close to 500 bytes while it waited, and 100,000 of them cost about 50 MB although they carry 10 MB. That figure is derived from the growth of the whole process, so it includes anything else that grew in those seconds; I did not measure librdkafka's allocations directly.

### A heap dump does not show this memory

The managed heap is the smallest column. Confluent.Kafka copies a message into a .NET object when `Consume` returns it, not when it is fetched, so the heap only ever saw the few messages the handler was working on. A GC metric will not show the queue either.

### Is it a full queue or a leak?

Put three lines in one graph: process memory, the managed heap, and [`fetchq_size`](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html#settings) for each consumer.

- **Process memory rises with `fetchq_size` and levels off when the queue is full:** it is the queue. Lower the limits.
- **The managed heap rises too:** look in your own code first, for example at messages kept in a list or a channel. A heap dump helps here.
- **Process memory keeps rising while the other two are flat:** it is not this queue, and lower limits will not stop it. Check that the service does not keep creating consumers or producers without disposing them. If it settles at a higher level instead of rising without end, it may be memory fragmentation: that is [how a librdkafka contributor tells it from a leak](https://github.com/confluentinc/librdkafka/issues/5218#issuecomment-4325647876). They suggest trying another allocator, jemalloc.

I measured only the first case. Check the client version as well: before librdkafka 1.5.0 the default of `queued.max.messages.kbytes` was [1048576](https://github.com/confluentinc/librdkafka/blob/v1.4.4/CONFIGURATION.md), about 1 GB, not 65536. With messages larger than about 10 KB the queue could grow that far; smaller ones stopped at 100,000 messages first (from the source, not measured).

### The queue goes over its limit by one fetch response

librdkafka [multiplies the setting by 1,000](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka.c#L2766-L2767), not 1,024, so the default limit is 65,536,000 bytes, 62.5 MB as counted here. The queue ended above it (63.2 to 63.3 MB with one partition, 65.0 to 65.2 with three) because the limit is checked before a fetch is sent, not while its response is added.

The reference says as much: the value "may be overshot by fetch.message.max.bytes", which is the per-partition fetch size, also known as `max.partition.fetch.bytes`, 1 MB by default. With three partitions that is up to 3 MB.

The last row raises it to 16 MB per partition, as a service might do for large messages. One response for three partitions can then carry 48 MB. The queue reached 105.6 MB in the eight runs, and the process grew by 152 to 153 MB.

It is not always that number. In 26 runs on GitHub's machines it was 105.4 to 106.2 MB in 25, and 75.3 MB in one. The sizes explain both. One partition's share of a response was about 15 MB. Four shares are 60 MB, still under the limit, so the client fetches again. The last response then brings one, two or three shares, and the queue ends at five to seven of them: 75 to 105 MB. I worked this out from the sizes; I did not log the responses. For a memory limit, count the most: the queue limit plus one full response.

The total a broker returns in one response is bounded by `fetch.max.bytes`, 50 MB by default, so a consumer with fifty partitions on one broker could overshoot by a similar amount without changing any setting. I measured three partitions and one broker, not that case.

## Lowering the limit to 4096 cut the growth to 14 to 17 MB

| Setting | Queued at the peak | Process grew by |
|---|---|---|
| `queued.max.messages.kbytes=4096`, 1,000-byte messages | 6.4 MB | 14–17 MB |
| the same, with `fetch.max.bytes` = 50 MB set explicitly (three runs) | 6.4 MB | 14–15 MB |
| the same, with `max.partition.fetch.bytes` = 16 MB and `fetch.max.bytes` not set (three runs) | 7.4 MB | 17 MB |
| the same, with `max.partition.fetch.bytes` = 16 MB and `fetch.max.bytes` = 50 MB set explicitly | 14.9 MB (**45.1 MB** in 1 of 25 later runs) | 27–28 MB (**70 MB** in that run) |
| `queued.min.messages=10000`, 100-byte messages | 3.4 MB (36,131–36,132 messages) | 20 MB |

With a 3.9 MB limit (4,096,000 bytes) the queue held 6.4 MB: the limit plus the fetch that crossed it. When the application has not set `fetch.max.bytes`, the client [lowers it to the queue limit](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_conf.c#L4536-L4556).

### Do not raise both fetch settings

The next three rows change the two fetch settings one at a time, then together:

- **`fetch.max.bytes` set to 50 MB**, with a partition's fetch still at 1 MB, changed nothing: 6.4 MB again.
- **`max.partition.fetch.bytes` raised to 16 MB**, with `fetch.max.bytes` left unset, added 1 MB: 7.4 MB.
- **Both together** held 14.9 MB in the eight runs. That is one partition's share of a response, and it is already over the limit. But the first response can carry all three partitions: in 1 of 25 runs on GitHub's machines the queue held 45.1 MB, and the process grew by 70 MB.

Neither setting alone moved the queue much. The two together more than doubled it, and once made it seven times as large. So if you lower the queue limit, do not raise both. If you must, plan for the limit plus one full response, here about 50 MB, not for the 14.9 MB.

### For small messages, lower `queued.min.messages`

For small messages the count limit is the one to lower. With `queued.min.messages=10000` the queue still reached about 36,000 messages, because one 1 MB fetch per partition carries roughly 8,000 to 9,000 messages of this size and three of them arrived on top of the limit.

## A lower limit slows a fast handler, until `fetch.queue.backoff.ms` is lowered too

For the slow handler above, a lower limit cost nothing: it handled 172 to 187 messages a second with every setting. The cost appears when the handler is fast. The next test uses a handler that takes no time and reads 240,000 messages, or stops after 15 seconds.

| 1,000-byte messages | Read rate |
|---|---|
| defaults (62.5 MB) | 280–300 MB/s |
| `queued.max.messages.kbytes=16384` | 62–127 MB/s |
| `queued.max.messages.kbytes=4096` | **12.7–39.7 MB/s** |
| `queued.max.messages.kbytes=1024` | **2.9–7.7 MB/s** |
| 4096 and `fetch.queue.backoff.ms=100` | 107–183 MB/s |
| 4096 and `fetch.queue.backoff.ms=10` | 240–256 MB/s |
| 1024 and `fetch.queue.backoff.ms=10` | 143–190 MB/s |

| 100-byte messages | Read rate |
|---|---|
| defaults (100,000 messages) | 142,473–144,657 messages/s |
| `queued.min.messages=10000` | **27,907–27,957 messages/s** |
| 10000 and `fetch.queue.backoff.ms=10` | 325,964–341,762 messages/s |

Within one run, the 4096 limit made the consumer between 7.5 and 23 times slower than the default, and the 1024 limit between 37 and 103 times.

The reason is a third setting. When a partition's fetch is skipped because the queue is over a limit, the next attempt for that partition is postponed by `fetch.queue.backoff.ms`, 1000 by default. A fast handler empties a small queue in milliseconds and then waits for the rest of the second. The reference describes the symptom: the property "may need to be decreased if the queue thresholds are set low and the application is experiencing long (~1s) delays between messages".

With the backoff at 10 ms the consumer with the 4096 limit read at 240 to 256 MB/s, close to the default. For the 100-byte messages the lowered pair was faster than the defaults (326,000 to 342,000 against about 143,000 messages a second), because the default 100,000-message limit is reached by a fast consumer too and then waits its second as well.

The reference adds that "low values may increase CPU utilization". In this test the slow consumer with the 4096 limit and a full queue used 0.31 to 0.44 s of CPU in ten seconds with the default backoff and 0.34 to 0.41 s with 10 ms, so no difference that this test could show. That is with three partitions; I did not measure a consumer with hundreds.

The rates in these tables come from runs of one to fifteen seconds against a broker on the same machine. Read them as ratios, not as what a consumer achieves over a network.

## `Pause` drops the queue, and `Resume` fetches it again

The last test lets the default consumer fill its queue, calls `Pause` on all three partitions at 8 seconds while it keeps calling `Consume`, and calls `Resume` at 14 seconds. Within 1 MB the same in all eight runs:

|  | Queued | Process memory | Fetched from the broker so far |
|---|---|---|---|
| Before the pause | 65.0 MB | 153–154 MB | 66 MB |
| 5.5 s into the pause | 0 | 85–86 MB | 66 MB |
| 6 s after the resume | 63.8 MB | 156–157 MB | 131 MB |

Pausing emptied the queue, and the memory went back to the operating system: the process shrank by 68 or 69 MB. In the source, the pause handler ends with the comment ["Flush partition's fetch queue"](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_partition.c#L2122-L2126). After the resume the consumer continued at the next offset, with no message skipped or repeated, and fetched the discarded 65 MB again.

Three consequences:

- **`Pause` is a way to give the memory back** while a consumer waits for something, for example a dependency that is down. Do it as the test did: pause every assigned partition and keep calling `Consume`. All partitions share one queue, and the flush [stops at the first message of another partition](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_queue.c#L246-L290). What is left is dropped only when `Consume` gets to it. So pausing one partition of several may free little at first (from the source, not measured).
- **Do not pause and resume all the time.** There is [an open report](https://github.com/confluentinc/librdkafka/issues/5218) of memory that keeps growing with hundreds of pauses a second. The cause is not confirmed, and I did not test it.
- **`Pause` is not free to use per message.** Every pause throws away what was fetched for that partition and every resume starts with a new fetch. In [the post on slow handlers and max.poll.interval.ms](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html) a loop that paused and resumed around every message delivered each message about 0.5 s late. I had measured that delay there without its cause; a queue that is emptied on every pause fits it.

## What to set

Start from a budget. For each consumer instance in the process, the queue can hold the lower of the two limits plus one fetch response. That was measured with one broker, without compression, keys or headers. Three things can add to it; I took them from librdkafka's source and documentation and did not measure them:

- **Several brokers:** each broker connection can have [one fetch request outstanding](https://github.com/confluentinc/librdkafka/wiki/FAQ#how-are-partitions-fetched), so count one response per broker.
- **Compression:** the fetch settings limit [compressed bytes](https://github.com/confluentinc/librdkafka/issues/2076#issuecomment-433687339), while the queue counts messages after decompression. One response can take several times more.
- **Keys and headers:** `queued.max.messages.kbytes` counts [only the message value](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_op.c#L1005-L1007). If your headers are large, add them yourself.

What the process needed on top of the queued bytes:

- **At the default limits** the process grew by roughly 500 bytes per queued message on top of the payload. With messages of 1 KB or more, that is about 100 MB per consumer instance that is behind; more if the fetch sizes were raised, or with many partitions, several brokers or compressed messages.
- **At lowered limits** a fixed part dominates and that figure under-predicts: the 6.4 MB queue came with 14 to 17 MB of growth, two to three times the queue itself. Take the growth for a lowered limit from the tables. If you raised both fetch settings, use the highest number there (70 MB), not the usual one.

The managed heap needs its own room: in a container with a memory limit, the .NET GC by default [lets the heap grow to 75% of that limit](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector#heap-hard-limit-percent), and this queue comes on top. If the two do not fit together, lower the percentage with `System.GC.HeapHardLimitPercent` in `runtimeconfig.json`, or with the environment variable `DOTNET_GCHeapHardLimitPercent`. The variable takes a hexadecimal value: `32` means 50%. I did not test this setting here.

```
var config = new ConsumerConfig
{
    // ...
    QueuedMaxMessagesKbytes = 4096,   // default 65536; one queue per consumer instance
    QueuedMinMessages = 10_000,       // default 100000; the limit that matters for small messages
    FetchQueueBackoffMs = 10,         // default 1000; without it a fast handler waits on a small queue
};
```

- **Handler slow compared with the network** (a database write or an HTTP call per message): a few MB of queue is tens of seconds to minutes of work. Lower `queued.max.messages.kbytes`, and `queued.min.messages` if the messages are small. The slow handler in this test lost nothing.
- **Handler fast** (in-memory aggregation, batching): lower `fetch.queue.backoff.ms` together with the limits, and measure the read rate before and after.
- **Several consumers in one process:** the limits multiply. Divide the budget by the number of instances.
- **Large fetch sizes:** the overshoot is one response. With a lowered queue limit, do not raise `fetch.max.bytes` and `max.partition.fetch.bytes` together, and keep `max.partition.fetch.bytes` only as large as the largest message needs. If you lower `fetch.max.bytes`, note that the client refuses a value below `message.max.bytes` (1,000,000 by default). In [the post on messages that are too large](https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html), a consumer with every size setting at its default read a 3,000,000-byte message, so a large message alone is not a reason to raise them.

### See the queue in production

Register a statistics handler and set `StatisticsIntervalMs`. One trap: with this consumer, every partition reported the same `fetchq_size`, the size of the shared queue. At the peak the three partitions each said 65.2 MB (65.0 in one run). Adding them up would have shown 196 MB that was not there. Take the largest value per consumer.

```
var consumer = new ConsumerBuilder<Ignore, byte[]>(config)   // config.StatisticsIntervalMs = 5000
    .SetStatisticsHandler((_, json) =>
    {
        using var doc = JsonDocument.Parse(json);
        long queued = 0;
        foreach (var topic in doc.RootElement.GetProperty("topics").EnumerateObject())
            foreach (var partition in topic.Value.GetProperty("partitions").EnumerateObject())
                queued = Math.Max(queued, partition.Value.GetProperty("fetchq_size").GetInt64());
        queuedBytes.Record(queued);   // a gauge of your own
    })
    .Build();
```

## What this does not cover

- **One broker, three partitions.** With several brokers the client can have [one fetch outstanding for each of them](https://github.com/confluentinc/librdkafka/wiki/FAQ#how-are-partitions-fetched), so the overshoot can be one response per broker. I did not measure that.
- **Uncompressed messages.** The payloads were random bytes without compression. A compressed topic was not measured.
- **`Assign`, not `Subscribe`.** The probe assigns partitions directly so that no rebalance interferes. A consumer in a group uses the same `Consume` call and the same settings, but I did not repeat the measurements with a group.
- **glibc on x64.** How much memory returns to the operating system after a pause, and the bytes per queued message, depend on the allocator. An Alpine image (musl) may behave differently.
- **The handler's own memory.** A handler that keeps messages in a channel or a batch of its own adds managed memory that these settings do not limit; [the post on parallel consumers](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html) caps the number of messages in flight.

## Checklist

- [ ]  The container's memory limit covers the runtime, the handler and, for every consumer instance in the process, the queue limit plus one fetch response per broker, with room for the cost per message, keys and headers.
- [ ]  You compared process memory with the managed heap before looking for a leak in your own code.
- [ ]  `queued.max.messages.kbytes` and, for small messages, `queued.min.messages` are set on purpose, not left at 65536 and 100,000 by default.
- [ ]  If the limits are low and the handler is fast, `fetch.queue.backoff.ms` is lowered too, and the read rate was measured.
- [ ]  `max.partition.fetch.bytes` is no larger than the largest message needs, and `fetch.max.bytes` was not raised together with it.
- [ ]  A dashboard shows `fetchq_size` per consumer, taken as the largest partition value, not the sum.
- [ ]  The memory was tested with a backlog, not only with a consumer that keeps up.

More: [a slow Kafka handler and max.poll.interval.ms](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html), [retry in place, pause the partition or use a retry topic](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html), [a parallel Kafka consumer in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html) and [Kafka in .NET, tested: where messages get lost, duplicated or stuck](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
