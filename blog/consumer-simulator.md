# Break it yourself: duplicate and out-of-order messages

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/consumer-simulator.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/consumer-simulator.html
- Summary: Redeliver a message after a crash, swap the order of two events, replay an old one. Watch four consumer designs handle it, and see which one keeps the read model right and sends the payment email exactly once.

Order #42 produces three events: **Placed**, **Paid**, **Shipped**. A consumer turns them into a read model and sends the customer a payment email. Kafka delivers at least once, and not always in the order you hope. Switch on some faults, pick a consumer design, and deliver the messages one by one.

[ ]  Crash before offset commit (Paid delivered twice) [ ]  Out of order (Paid arrives before Placed) [ ]  Old Placed replayed at the end

### Kafka: deliveries

### Consumer

Waiting for the first message.

### Read model: order 42

### Side effects

Deliver the messages to see the result.

**Try this**

1. **Naive** + *Crash before offset commit*: the customer gets two payment emails.
2. **Naive** + *Old Placed replayed*: a shipped order goes back to Placed.
3. **Processed-ids table** + *Out of order*: no duplicates, but Paid is lost, because its update found no row.
4. **Version check** + *Out of order*: same trap. The version check rejects stale events, but cannot apply an event for a row that does not exist yet.
5. **Versioned upsert** + all three faults: right state, one email.

## Which design survives which fault

| Consumer design | Duplicate delivery | Out of order | Old event replayed |
|---|---|---|---|
| Naive | ✖ email twice | ✖ Paid lost | ✖ goes backwards |
| Processed-ids table | ✔ | ✖ Paid lost | ✔ |
| Version check (update) | ✔ | ✖ Paid lost | ✔ |
| Versioned upsert | ✔ | ✔ | ✔ |

The full explanations, with .NET and PostgreSQL code: [Idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) and [Ordering with Kafka](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html). Also try the [outbox simulator](https://hunggithubuser.github.io/reliable-backend/blog/outbox-explainer.html).
