# Break it yourself: the outbox pattern, interactive

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/outbox-explainer.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-24
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/outbox-explainer.html
- Summary: Crash the service, take Kafka down, redeliver messages. See how "save, then publish" loses orders, and how an outbox with an idempotent consumer copes.

An order service saves an order and tells billing about it through Kafka. A crash between the two leaves them disagreeing. See it happen, then see how an outbox prevents it.

**Start here**

1. Press **Next step** once. The order is saved.
2. Press **Crash now**, then **Restart service**. Billing never hears about the order.
3. Click **Transactional outbox** and do the same. After the restart, billing gets its message.

The full explanation, with code: [The outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html).

[ ]  Kafka is down [x]  Consumer is idempotent

## Order service running

## PostgreSQL

## Kafka topic “orders” up

## Billing consumer

**Things to try**

- **Save, then publish:** run step 1, then crash. The order exists, billing never hears about it.
- **Save, then publish:** tick “Kafka is down” and step through. Same loss, no crash needed.
- **Publish, then save:** run step 1, then crash. Billing charges for an order that does not exist.
- **Outbox:** crash anywhere, take Kafka down, restart. No saved order is lost. Crash between “publish” and “mark”, restart, and the message is delivered twice.
- **Outbox:** do that again with “Consumer is idempotent” unticked. Now the customer is charged twice. That is why the outbox and idempotent consumers come as a pair; see [Idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

Next: the [consumer simulator](https://hunggithubuser.github.io/reliable-backend/blog/consumer-simulator.html). Redeliver, reorder and replay messages, and see which consumer design survives. For your own handler, make a [crash map](https://hunggithubuser.github.io/reliable-backend/blog/crash-map.html).

What this page leaves out: [what the relay does when a publish fails](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html), and [why outbox rows can be skipped or published out of order](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).

Written with AI tools.
