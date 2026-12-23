# Break it yourself: the outbox pattern, interactive

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/outbox-explainer.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-23
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/outbox-explainer.html
- Summary: Crash the service, take the broker down, redeliver messages. See exactly how 'save then publish' loses orders, and how the transactional outbox and an idempotent consumer survive it.

An order service saves an order and tells billing about it through Kafka. A crash between the two leaves them disagreeing. Of the strategies below, only the outbox with an idempotent consumer survives such a crash. Try to break it: step through a strategy, press **Crash now** at the worst possible moment, take Kafka down, and restart the service. The full explanation is in the article [The outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html).

[ ]  Kafka is down [x]  Consumer is idempotent

### Order service running

### PostgreSQL

### Kafka topic “orders” up

### Billing consumer

**Things to try**

- **Save, then publish:** run step 1, then crash. The order exists, billing never hears about it.
- **Save, then publish:** tick “Kafka is down” and step through. Same loss, no crash needed.
- **Publish, then save:** run step 1, then crash. Billing charges for an order that does not exist.
- **Outbox:** crash anywhere, take Kafka down, restart. No saved order is lost. Crash between “publish” and “mark”, restart, and the message is delivered twice.
- **Outbox:** do that again with “Consumer is idempotent” unticked. Now the customer is charged twice. That is why the outbox and idempotent consumers come as a pair; see [Idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

Next: the [consumer simulator](https://hunggithubuser.github.io/reliable-backend/blog/consumer-simulator.html). Redeliver, reorder and replay messages, and see which consumer design survives.
