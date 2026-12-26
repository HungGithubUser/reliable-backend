# MassTransit reliability in .NET: what the tests showed

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-27
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html
- Summary: MassTransit on RabbitMQ: event never sent, handled twice, or in _error? Find the test and the fix. v8 after 31 December 2026: stay, pay for v9, or leave.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · A guide to the MassTransit articles on this site · [the tests](https://github.com/HungGithubUser/reliable-orders)

What do you see in your service? Find the symptom, read the one-line answer, and open the post for the test and the fix.

- [**An event was never sent, or `Publish` hangs**](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html#publish): a `Publish` after the save, a broker outage without a deadline, or an outbox that gives up or blocks.
- [**A handler ran twice**](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html#twice): the connection closed before the ack, or the inbox did not recognise the copy.
- [**Messages land in `_error`, block the queue or vanish**](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html#error): no retry, a retry that holds the queue, or a consumer that dies.
- [**You are setting up a new endpoint**](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html#settings): the settings that matter most, in one table.

Unless a line says otherwise, the tests use MassTransit 8.5 with RabbitMQ 4.1. Articles that make a measured claim link their tests, in [reliable-orders](https://github.com/HungGithubUser/reliable-orders). The conditions and limits are in the articles.

**Still on MassTransit v8?** The last day of support is [31 December 2026](https://massient.com/). Your services do not stop the next day, and v8 stays available under its open-source license.

- **Yearly revenue under $1 million?** Ask first if you qualify for the free v9 license.
- **State machine sagas, or many services?** Look at the price of v9 first. Moving state machine sagas to Wolverine means a complete rewrite.
- **A few simple consumers?** Leaving is realistic too.
- **No time now?** Stay on 8.5.13, and set a date to decide.

[Prices, risks, and what a switch leaves behind](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html#v8)

## An event was never sent, or `Publish` hangs

- [The state was saved, but the outbox table is empty](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html): with the bus outbox, a `Publish` after `SaveChangesAsync` outside a consumer is silently dropped. The fix is to swap two lines. Reproduced on 8.3.2 and 8.5.13 against real PostgreSQL, with the in-memory transport. [Other ways to skip the outbox](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html#other-ways), such as `IBus`, a new scope or a consumer endpoint without it, are on the same page, with a check for your tests.
- [`Publish` hangs while RabbitMQ is away](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html): without a token it never threw, and was still pending after 150 s against a frozen broker. Pass a token with a deadline and set your own `MessageId`, or let the EF Core bus outbox send it. A cancelled publish means "maybe delivered": with the default heartbeat, 4 of 4 still arrived after a freeze. Use 8.5.13 or later: on an earlier 8.x, a user [reported](https://github.com/MassTransit/MassTransit/issues/6271) publishes that ignored the cancelled token, which the maintainer could not reproduce on 8.5.13 (not in my tests).
- [Your own outbox lost a message, or is stuck behind one](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html): marking a failed row as processed lost it after a one-off failure; stopping left 3 messages stuck behind a poison one. Retry, then park the row, but do not count a broker outage as a try: that parked 2 healthy messages. Later messages overtake a parked one, so if order matters, stop at the failed row and alert. Tested with the in-memory transport.
- [Your own outbox sends messages again](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html): in EshopModularMonoliths, one failed publish left all 5 rows unprocessed, and the next pass sent 3 duplicates. Two processors whose passes overlapped delivered 20 checkouts 40 times. The tested fix locks the rows, limits the batch and stops at the first failure. Tested with the in-memory transport.
- For comparison, [Wolverine's durable outbox](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html) (WolverineFx 7.1.1): in a 20 s outage all 200 orders committed and all 200 messages arrived. Turn on publisher confirms there: without them, a broker that froze and was then killed lost all 50 messages.

## A handler ran twice

- [RabbitMQ restarted or froze in the middle of a message](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html): when the connection closed before the ack, the ack failed and both messages ran again (4 side effects for 2 messages). A 20-second freeze with the default heartbeat caused no duplicates in that test. Key the side effect by `MessageId`, and pass `context.CancellationToken` into your work, so that the first run stops early.
- [The EF Core inbox let a duplicate through](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html): it drops copies with the same MessageId, for 30 minutes by default. After that window (3 s in the test), or with a new MessageId, the consumer ran twice.
- [Whatever the cause](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html): every pipeline that loses nothing delivers some messages twice, so the handler has to make duplicates harmless. MassTransit's EF Core inbox does that for writes in its DbContext and for messages the consumer sends, not for an email or a card charge.

## Messages land in `_error`, block the queue or vanish

- [One failing message goes straight to `_error`, or holds up the rest](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html): by default the handler runs once. At concurrency 1, `Interval(3, 1 s)` delayed every message behind it by at least 3 s. Delayed redelivery plus retry kept the queue moving, but ran the handler 6 times; without the delayed-exchange plugin the endpoint stopped consuming.
- [`_error` shows 23505 or 40001 from the inbox](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html): copies of one MessageId arrived at the same time. The consumer ran once, but without a retry each losing copy failed and went to `_error`. Configure a message retry before `UseEntityFrameworkOutbox`.
- [A message vanished, with no `_error` entry](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html): a consumer that was cut off mid-message lost it after 21 tries on a quorum queue. `_error` catches exceptions only, so give the queue a dead-letter exchange. Look in the `_skipped` queue too: messages that no consumer on the endpoint handles [go there](https://masstransit.massient.com/documentation/concepts/exceptions) (from the docs, not in my tests). The limit of 21 deliveries was the same on RabbitMQ 4.1.8 and 4.4.2.
- [An endpoint stopped, or the whole bus](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html#masstransit): one handler ran longer than RabbitMQ's consumer timeout (30 minutes by default) and ignored `context.CancellationToken`. On RabbitMQ 4.1.8 the other endpoint and publishing stood still too; on 4.4.2 only that endpoint did. Pass the token, and give slow work its own deadline.

## The settings that matter most

| Setting (default) | Set it to | Otherwise |
|---|---|---|
| Token on `Publish` (none, no timeout) | A deadline, for example 10 s, linked to the stopping token | A frozen broker holds the caller, and its transaction |
| `UseMessageRetry` (none) | Short: seconds, not minutes. Put it before `UseEntityFrameworkOutbox`. With `ConfigureEndpoints`, [set both for every endpoint in one callback](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html) | One database blip sends the message to `_error` |
| `UseDelayedRedelivery` (none) | For longer waits, placed before the retry. Later messages overtake the one that waits, so do not use it where order matters. Handler calls are (1 + retries) × (1 + redeliveries). On 8.5 it needs the delayed-exchange plugin on every node. The plugin is archived and keeps a delayed message on one node only. Its last release is for RabbitMQ 4.2, so [do not use this on 4.3 or later](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html#todo) | Long waits hold a concurrency slot; without the plugin, the endpoint stops |
| `Ignore<T>` (none) | Exceptions that never succeed, in the retry and in the redelivery policy | A bad message runs every attempt |
| `DuplicateDetectionWindow` (30 minutes) | The longest time a copy can still come back, including a replay from `_error`. Set [the same value in every service that shares the tables](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html#todo), also one that only publishes: each deletes rows by its own window | A late copy runs again |
| Dead-letter exchange on a quorum queue (none) | One for every queue, by policy if the queue exists. [Create the exchange, a queue and the binding first](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html): without them the message is still lost | The broker drops a message after 21 deliveries |

## MassTransit v8 after 31 December 2026: stay, pay for v9, or leave

Prices and licenses were read on 25 December 2026.

| Choice | Cost | Main risk |
|---|---|---|
| [**Stay on v8**](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html#stay) | No license fee ([Apache 2.0](https://www.nuget.org/packages/MassTransit/8.5.13)) | Plan without fixes for new bugs or security problems |
| [**Pay for v9**](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html#v9) | [$4,000 a year or $400 a month](https://massient.com/) for one product line; $12,000 or $1,200 for several. Under $1 million in yearly revenue you may get it free, without support | The outbox tables changed. I did not test v9 |
| [**Leave**](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html#leave) | Often no license fee, but your own hours | With Wolverine, unsent outbox rows and messages in `_error` [stay behind, without an error](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html#waiting) |

### If you stay on v8

- **Use 8.5.13, and pass `context.CancellationToken` into your work.** [8.5.12 did not consume again after a reconnect that was never answered](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html). On both versions, a handler that hangs and ignores the token [can keep the other endpoints of its bus away](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html#hung-handler) after a lost connection, while the bus reports `Healthy`. So alert on a queue with 0 consumers too.
- **Read the [v9 change log](https://masstransit.massient.com/reference/change-log) each month.** For each fix, ask if your service uses that part.
- **Run `dotnet list package --vulnerable --include-transitive` in CI.** It finds published security advisories.

### If you pay for v9

- **What you get:** new versions and email support, at [one price for all developers, services and messages](https://massient.com/). If you stop paying, you can keep using the versions released while you paid.
- **A [license key](https://masstransit.massient.com/configuration/license)** in your configuration. One key covers development, CI and production, and every machine that runs MassTransit needs it, developer laptops and CI included. Without it, v9 fails at startup with ["License must be specified"](https://github.com/MassTransit/MassTransit/discussions/6253).
- **A database migration:** [9.1 changed the outbox tables](https://masstransit.massient.com/reference/change-log). Apply the migrations before the rollout, and try them first on a copy.
- **.NET 10, if you use the EF Core outbox:** [that package](https://www.nuget.org/packages/MassTransit.EntityFrameworkCore/9.3.1) is built only for .NET 10 and 11 since 9.3.
- **Delayed redelivery on RabbitMQ:** [since 9.1 it can work with queues](https://masstransit.massient.com/reference/change-log). That matters if you need RabbitMQ 4.3 or later (from the change log, not in my tests).

### If you leave: where to

| Library | Price | Can it read v8 messages that wait in the queue? |
|---|---|---|
| Wolverine 7.4.3 | [MIT license](https://www.nuget.org/packages/WolverineFx/7.4.3). Needs .NET 10 | Yes, on [RabbitMQ, Azure Service Bus and Amazon SQS](https://wolverinefx.net/guide/migrating-to-wolverine.html), but only with `UseMassTransitInterop()` and [one message type per queue](https://wolverinefx.net/tutorials/interop#interop-with-masstransit). I tested RabbitMQ |
| NServiceBus | [Free up to 3 endpoints and 10,000 messages a day](https://particular.net/pricing), then from €0.69 per endpoint per day. [Free for organizations with financials under $1 million](https://particular.net/pricing/small-business-program) | With a converter in your code: [their sample](https://docs.particular.net/samples/pipeline/masstransit-messages/). Not tested |
| Brighter 10.8.2 | [MIT license](https://www.nuget.org/packages/Paramore.Brighter/10.8.2) | It has [a package for the MassTransit format](https://www.nuget.org/packages/Paramore.Brighter.Transformers.MassTransit). Not tested |
| Rebus 8.11.0 | [MIT license](https://www.nuget.org/packages/Rebus/8.11.0) | I found no support for it. Not tested |
| A free fork of v8: [ForkForward Cargo](https://github.com/ForkForward/dotnet-cargo) or [OpenTransit](https://opentransitlab.github.io/OpenTransit/) | Apache 2.0. Neither had a stable release on 25 December 2026. Cargo has previews, made from 8.5.12 and not 8.5.13. OpenTransit plans its first packages after v8 support ends, only for .NET 10 and later | Not tested. Both start from the v8 code |

I found no measured time for a switch. Move one small service first and write down the hours. For Wolverine, [its guide](https://wolverinefx.net/guide/migrating-to-wolverine.html) says that state machine sagas need a complete rewrite, and that messages defined as interfaces must become concrete types. Simple consumers can keep their `IConsumer<T>` shape at first.

### What happens to waiting messages

**Messages in the queue can move to the new library. Unsent outbox rows and messages in `_error` stay behind, without an error.** This is what a test of the switch from MassTransit 8.5.13 to Wolverine 7.4.3 showed, on the same RabbitMQ 4.1 queue and PostgreSQL database, in 5 of 5 runs ([the tests are on GitHub](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/MassTransitSwitch.Tests)):

| Left behind by v8 | After the switch to Wolverine |
|---|---|
| Messages in the queue, and one waiting for a delayed retry | Handled once |
| Unsent rows in `OutboxMessage` | Never sent. Wolverine has its own tables and does not read this one |
| A message in `_error` | Stays there |
| A second copy of a message that v8 had already handled | Handled again. The v8 inbox is not read either |

Two settings on the Wolverine side decided the result:

- **Without `UseMassTransitInterop()` the messages were lost.** With the message type set as the default for the queue, the handler ran with empty fields and the queue was emptied, without an error.
- **With `AutoProvision()` and the default dead-letter queue, Wolverine did not start** (`PRECONDITION_FAILED`): the existing queue has other arguments. Nothing was lost. Use [`DeadLetterQueueMode.InteropFriendly`](https://wolverinefx.net/guide/messaging/transports/rabbitmq/deadletterqueues.html): in three runs, Wolverine started and kept every failed message, with and without a message database. **`DisableDeadLetterQueueing()` also starts, but without a message database Wolverine lost the failed message** (3 of 3 runs, Wolverine 7.4.3).

The safe order. In the test, every message was handled exactly once:

1. Stop everything that publishes, but keep the v8 service running, with its outbox delivery.
2. Fix the cause of the messages in `_error`, and move them back to the queue while v8 still runs.
3. Wait until four places are empty: the queue (also unacked messages), the delayed exchange, `_error` and `OutboxMessage`. The queue alone is not enough: it was empty while one message still waited for its delayed retry.
4. Stop v8 and count `OutboxMessage` once more. If it is not 0, start v8 again with its consumers and go back to step 3. At 0, start the new service, then the publishers.

Already switched, and rows are left in `OutboxMessage`? For rows with an `OutboxId`, start v8 once more with the outbox delivery but without consumers. In the test it sent them, and Wolverine handled each once. Rows with an `InboxMessageId`, which a killed v8 can leave, are not sent that way: check at the receiver which events are missing, and publish only those.

Want a second pair of eyes before the switch? [I review one service in a week](https://hunggithubuser.github.io/reliable-backend/review.html): €450 fixed, serious findings come with a failing test or a step-by-step scenario, and no fee if you find nothing useful.

## What to check in your own code

- A cancelled or timed-out `Publish` is treated as "maybe delivered": set your own `MessageId` from the first attempt and retry with the same one. A second `Publish` call gets a new id, also from a retried handler, and in my test so did MassTransit's own resend after a broken connection. `UseMessageRetry` and delayed redelivery keep the id of the incoming message.
- With the bus outbox, every publish outside a consumer happens before the `SaveChangesAsync` that should carry it, and every service that changes state and publishes uses the outbox. Every consumer endpoint that publishes has its own `UseEntityFrameworkOutbox`: the bus outbox does not cover it.
- Side effects are idempotent: a unique constraint on the message id plus the consumer name (with the id alone, a second consumer of the same message would skip its work), written in the same transaction as the side effect, and the message id passed as the idempotency key to external APIs that take one.
- A business key with a unique constraint covers messages that are published again with a new MessageId.
- There are alerts on the error queue depth and on the age of the oldest unpublished outbox row.

## Checking your own service

The questions behind all of these, in one list: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html). For a second pair of eyes on a real service: [the reliability review](https://hunggithubuser.github.io/reliable-backend/review.html). The broker side is in [RabbitMQ in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html), and the database side in [EF Core and PostgreSQL reliability in .NET](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
