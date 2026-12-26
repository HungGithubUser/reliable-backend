# Crash map: where can your message handler lose an order or charge twice?

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/crash-map.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-24
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/crash-map.html
- Summary: Put your handler's steps in your order. See what the customer gets if the process stops after each step, and the smallest change that fixes it. For Kafka and RabbitMQ.

Enter the steps of your handler. See what the customer gets if the process stops after each one, and the smallest fix.

**Example: the process stops after the charge**

1. Charge the card
2. ✕ Process stops
3. Broker sends the message again
4. Charge the card

Customer charged twice

By Duong Quang Hung · For Kafka and RabbitMQ · Runs in your browser. Your settings are not sent

**This page needs JavaScript to calculate a map for your own handler.** Here is the most common case as text. A handler charges the card, saves the payment, publishes a message and then tells the broker it is done. If the process stops:

- **after the charge:** the customer is charged twice
- **after the save:** charged twice, and saved twice
- **after the publish:** charged twice, saved twice, and the other services are told twice

**The change:** send an idempotency key with the charge, save the message ID in the same transaction as the payment, and use an outbox for the new message. More in [Idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

### Is your real code like this map?

The map cannot see your code. Send me one consumer, handler or outbox relay. Within 3 working days you get a short written reply with the failure cases I see in it. Free, up to 4 a month, no call. Send only code you are allowed to share, without names and secrets.

[Get a free first look](https://hunggithubuser.github.io/reliable-backend/review.html#free)

Is it already happening? [I fix one bug for a fixed price, from $60](https://hunggithubuser.github.io/reliable-backend/bugfix.html).

## What the map leaves out

- **Exceptions.** The map covers one crash, then a normal run. It does not cover a second crash, a database or broker failure, or an exception in the handler.
- **Half-finished steps.** If the process stops during the charge, you may not know if it worked. Treat it like a stop just after the charge.
- **Lost publishes.** A publish or an ack counts as finished when the broker has confirmed it. Without [publisher confirms](https://www.rabbitmq.com/docs/confirms) (RabbitMQ) or an awaited [ProduceAsync](https://docs.confluent.io/kafka-clients/dotnet/current/overview.html) (Kafka), the new message can be lost. For RabbitMQ I tested this with a full queue: [RabbitMQ publisher confirms](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html). To see step by step why a crash loses a publish, try the [outbox simulator](https://hunggithubuser.github.io/reliable-backend/blog/outbox-explainer.html).
- **Two copies at the same moment**, and messages in the wrong order. For wrong order, try the [consumer simulator](https://hunggithubuser.github.io/reliable-backend/blog/consumer-simulator.html).
- **Kafka details.** The group already has a saved position, and no later message is committed in between. The repeat comes when the group notices the crash, not at once.
- **Things that expire.** Stripe can remove idempotency keys after 24 hours, and IDs in Redis often have an end time. A repeat after that is new work.
- **Unique keys.** The map assumes that a second save works. If your table has a unique key for the order, it fails instead.

## Where the rules come from

The map is a calculation from the rules below. I did not run every combination against a broker.

**Show the rules with their tests and documentation**

| Rule | Evidence |
|---|---|
| Kafka default: the position can be saved before your handler has finished | Test [With_default_settings_the_offset_of_an_unfinished_message_is_committed](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/OffsetCommitTests.cs) · [client settings](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) |
| StoreOffset after the work: only finished messages are saved, but a crash can repeat them | Test [With_manual_offset_store_only_finished_messages_are_committed](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/OffsetCommitTests.cs) · [article, also on Commit](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html) |
| RabbitMQ: a message without an ack comes back; with autoAck it is gone | Two tests in [ConsumerRedeliveryTests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/ConsumerRedeliveryTests.cs) · [RabbitMQ documentation](https://www.rabbitmq.com/docs/confirms) |
| A message ID saved with the work stops the second run | Test [Projector_applies_a_redelivered_message_only_once](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/ReliabilityTests.cs) |
| The same idempotency key gives one charge | [Test with my own order service](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/HttpResilience.Tests/StandardResilienceDuplicatePostTests.cs) (orders, not cards) · [Stripe documentation](https://docs.stripe.com/api/idempotent_requests) |
| Outbox: the message waits in the database until it is published, and may be published twice | Tests in [FaultInjectionTests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/FaultInjectionTests.cs) and [ReliabilityTests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/ReliabilityTests.cs) |
| A message ID saved separately can be out of step with the work | Not tested with a broker. It follows from two separate writes: a crash can come between them. Explained in [Idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) |

Written with AI tools.
