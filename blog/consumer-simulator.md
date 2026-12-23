# Break it yourself: duplicate and out-of-order messages

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/consumer-simulator.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-23
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/consumer-simulator.html
- Summary: Redeliver a message after a crash, swap the order of two events, replay an old one. Watch four consumer designs handle it, and see which one keeps the read model right and sends the payment email exactly once.

A message broker can hand your consumer the same message twice, or an old one after a newer one. Break this consumer, and see what the customer would notice.

**Start here**

1. Tick *Crash before offset commit*.
2. Press **Deliver all**. The **Naive** consumer sends the customer two payment emails.
3. Click **Versioned upsert** and press **Deliver all** again. Same crash, one email.

Order #42 produces three events: **Placed**, **Paid**, **Shipped**. A consumer turns them into a read model, the row that your screens show, and emails the customer when the order is paid. Pick one of four consumer designs, tick the faults, and deliver. **Deliver next** goes one message at a time.

[ ]  Crash before offset commit (Paid delivered twice) [ ]  Out of order (Paid arrives before Placed) [ ]  Old Placed replayed at the end

### Kafka: deliveries

### Consumer

Waiting for the first message.

### Read model: order 42

### Side effects

Deliver the messages to see the result.

**More to try**

1. **Naive** + *Old Placed replayed*: a shipped order goes back to Placed.
2. **Processed-ids table** + *Out of order*: no duplicates, but Paid is lost, because its update found no row.
3. **Version check** + *Out of order*: same trap. The version check rejects stale events, but cannot apply an event for a row that does not exist yet.
4. **Versioned upsert** + all three faults: right state, one email.

## Which design survives which fault

| Consumer design | Duplicate delivery | Out of order | Old event replayed |
|---|---|---|---|
| Naive | ✖ email twice | ✖ Paid lost | ✖ goes backwards |
| Processed-ids table | ✔ | ✖ Paid lost | ✔ |
| Version check (update) | ✔ | ✖ Paid lost | ✔ |
| Versioned upsert | ✔ | ✔ | ✔ |

## Where a real consumer differs

- **The email is not safe yet.** Here the crash always comes after the database commit and the email. A real one can also come between those two. If the commit came first, the three designs that skip duplicates never send the email. If the email came first, any design can send it twice. Write the email to an outbox table in the same transaction, and send it with an [idempotency key](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#downstream-keys).
- **Versioned upsert is only tested here with Paid before Placed.** If Shipped overtakes Paid, it skips Paid as stale, and no payment email goes out. And when Paid comes first, the customer is still empty at that moment, so the Paid event must carry what the email needs.
- **The naive Placed overwrites the row.** With a plain `INSERT` and a primary key, the replay fails with an error instead of moving the order back.
- **Kafka keeps order inside one partition.** Out of order happens when one order's events reach two partitions, go through a retry topic, or are published by two relays at once. A producer without idempotence can also swap messages when it retries.
- **RabbitMQ repeats messages too:** a consumer that dies before its ack gets the message again.

The full explanations, with .NET and PostgreSQL code: [Idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) and [Ordering with Kafka](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html). Also try the [outbox simulator](https://hunggithubuser.github.io/reliable-backend/blog/outbox-explainer.html).
