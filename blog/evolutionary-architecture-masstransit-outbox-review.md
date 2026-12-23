# A MassTransit outbox bug worth checking for: Publish after SaveChanges, found in evolutionary-architecture-by-example

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-23
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html
- Summary: A reliability review of the MassTransit messaging in evolutionary-architecture-by-example. With the bus outbox, Publish after SaveChangesAsync silently drops the event: reproduced on MassTransit 8.3.2 and 8.5.13 against real PostgreSQL. Plus an unregistered consumer, a service without an outbox, and the fixes.

Duong Quang Hung · 16 December 2026 · Code read at commit [441a7cd](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/tree/441a7cd94d3acfbac7d210a95ea8e78429fc9f47) · Finding 1 reproduced with [a test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/BusOutboxPublishOrderTests.cs) on MassTransit 8.3.2 and 8.5.13

[evolutionary-architecture-by-example](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example) is a well-loved .NET reference (over 3,500 stars) that walks one fitness-club application from a simple monolith to modules, an extracted microservice and tactical DDD, one chapter at a time. Chapter 3 onwards wires the parts together with MassTransit over RabbitMQ, and the Passes module uses MassTransit's Entity Framework outbox. I read that messaging the way I would in a paid [reliability review](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html): follow each event from the code that raises it to the code that handles it.

The consumer side is done properly. The publishing side has one bug that I could reproduce in a test, and it is an easy one to copy: **with MassTransit's bus outbox, calling `Publish` after `SaveChangesAsync` drops the message without an error.** The project's own integration tests cannot see it. Below: what is right, the reproduced bug, and three things found by reading only, each linked to the exact lines at commit [`441a7cd`](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/tree/441a7cd94d3acfbac7d210a95ea8e78429fc9f47) (Chapter 4, the latest).

## What is already right

- **The Passes consumer uses the consumer outbox and inbox.** [`UseEntityFrameworkOutbox<PassesPersistence>`](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Passes/Fitnet.Passes.Api/RegisterPass/ContractSignedEventConsumerDefinition.cs#L20) on the receive endpoint means MassTransit [opens a transaction, runs the consumer, saves and commits](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/EntityFrameworkOutboxContextFactory.cs#L47-L104), with an inbox row per message. The new pass and the `PassRegisteredEvent` the consumer publishes are stored together, and a redelivered `ContractSignedEvent` is recognised as a duplicate. In a consumer like this one, publishing after your own `SaveChangesAsync` is fine, because the middleware saves again.
- **Retries are layered**: three quick retries, then redelivery at growing intervals ([definition](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Passes/Fitnet.Passes.Api/RegisterPass/ContractSignedEventConsumerDefinition.cs#L11-L19)), so a short database outage does not send messages straight to the error queue.
- **The outbox tables live in the module's own DbContext**, so the state change and its messages share one transaction.

## 1. Published after SaveChanges, the event is dropped (reproduced)

The Passes module turns on the *bus* outbox too ([`UseBusOutbox()`](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Passes/Fitnet.Passes.Api/Common/EventBus/Outbox/OutboxExtensions.cs#L11)), which covers messages published outside a consumer, such as from an HTTP endpoint. The endpoint that marks a pass as expired does this ([source](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Passes/Fitnet.Passes.Api/MarkPassAsExpired/MarkPassAsExpiredEndpoint.cs#L28-L31)):

```csharp
pass.MarkAsExpired(timeProvider.GetUtcNow());
await persistence.SaveChangesAsync(cancellationToken);
var passExpiredEvent = PassExpiredEvent.Create(pass.Id, pass.CustomerId, timeProvider.GetUtcNow());
await publishEndpoint.Publish(passExpiredEvent, cancellationToken);
```

With the bus outbox, `Publish` does not send anything. It [adds an `OutboxMessage` entity to the DbContext](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/EntityFrameworkScopedBusContext.cs#L59-L82), and the message only exists once a `SaveChangesAsync` stores it. Here that save has already happened, nothing saves afterwards, and the request scope ends. The pass is marked expired, the endpoint returns 204, and `PassExpiredEvent` is never stored or sent. No exception, no log line.

I reproduced this with a [small test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/BusOutboxPublishOrderTests.cs) against real PostgreSQL (Testcontainers) and MassTransit's EF outbox with `UseBusOutbox()`, run on both **MassTransit 8.3.2, the version the project uses**, and 8.5.13. The test project in the repository pins 8.5.13; the 8.3.2 run was the same test with the MassTransit packages set to 8.3.2:

- `Publish`, then `SaveChangesAsync`: the consumer receives the message in about a second.
- `SaveChangesAsync`, then `Publish`: after 15 seconds (longer than the outbox delivery service's 10-second default query delay) the consumer has received nothing, the state change is in the database, and the outbox table holds **0** messages.

**Why the project's test passes anyway:** the integration tests replace the application's whole MassTransit setup with [`AddMassTransitTestHarness`](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet.Common/Fitnet.Common.IntegrationTestsToolbox/TestEngine/EventBus/EventBusExtensions.cs#L21), which has no outbox, so `Publish` goes straight to the harness and the "event was published" assertion holds. A test that replaces the outbox cannot find outbox bugs. Keep the real outbox in at least one test, with a real database, as above.

**The fix** is to swap two lines, so the message joins the same transaction:

```csharp
pass.MarkAsExpired(timeProvider.GetUtcNow());
await publishEndpoint.Publish(PassExpiredEvent.Create(pass.Id, pass.CustomerId, timeProvider.GetUtcNow()), cancellationToken);
await persistence.SaveChangesAsync(cancellationToken);
```

It is worth searching your own code for this order: with the bus outbox on, every `Publish` or `Send` outside a consumer has to come before the save.

## 2. The Offers consumer is only registered in its test

Read, not run. `PassExpiredEvent` is meant to reach [PassExpiredEventConsumer](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Offers/Fitnet.Offers.Api/Prepare/PassExpiredEventConsumer.cs#L8) in the Offers module, which prepares an offer for the customer. But the monolith has one MassTransit registration, in the Passes module, and it [adds consumers from the Passes assembly only](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Passes/Fitnet.Passes.Api/Common/EventBus/EventBusModule.cs#L20). `AddOffers` registers data access and the mediator, no consumers. The [Offers test registers the consumer itself](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Offers/Tests/Fitnet.Offers.IntegrationTests/Prepare/PrepareOfferTests.cs#L19), so it passes. So even with point 1 fixed, I would expect no queue for this consumer and no offers in the running application. A test that boots the host's real bus registration and asserts which consumers it has would catch this class of bug.

The consumer also [saves the offer and then publishes directly](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Offers/Fitnet.Offers.Api/Prepare/PassExpiredEventConsumer.cs#L18-L21), without the outbox the Passes consumer uses. If the publish fails, a retry runs the whole consumer again and stores a second offer. Giving it the same `UseEntityFrameworkOutbox` setup as the Passes consumer fixes both the lost event and the duplicate.

## 3. The Contracts service publishes without an outbox

Read, not run. The extracted Contracts microservice signs a contract by [committing, then publishing `ContractSignedEvent`](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet.Contracts/Src/Fitnet.Contracts.Application/SignContract/SignContractCommandHandler.cs#L20-L25) straight to RabbitMQ; its [MassTransit setup](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet.Contracts/Src/Fitnet.Contracts.Infrastructure/EventBus/EventBusModule.cs#L15) has no outbox. If the broker is unreachable or the process stops between the two lines, the contract is signed and the customer never gets a pass, which is the event the whole Passes flow starts from. This is the classic dual write the [outbox pattern](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) exists for, and the Passes module already shows the setup; the Contracts service needs the same, with `Publish` before the save.

## Smaller notes

- **Scheduled redelivery needs a scheduler.** `UseScheduledRedelivery` reschedules through a [message scheduler](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Contexts/Context/ScheduleMessageRedeliveryContext.cs#L28), and I found none configured (no delayed-exchange or other scheduler in the bus setup or the Aspire host). Check that the 5-minute, 3-hour, 8-hour and 1-day redeliveries actually happen before relying on them; RabbitMQ's delayed redelivery needs the delayed-message plugin or a scheduler such as Quartz.
- **The duplicate window is 30 seconds** ([source](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Passes/Fitnet.Passes.Api/Common/EventBus/Outbox/OutboxExtensions.cs#L12)), down from MassTransit's [default of 30 minutes](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/Configuration/Configuration/EntityFrameworkOutboxConfigurator.cs#L31). Inbox rows are cleaned up after it, so a duplicate that arrives later is processed again. Fine if duplicates only come from fast redeliveries; for anything slower, keep the default or make the consumer itself idempotent.

## The checklist this comes from

- [ ]  With an outbox, every publish outside a consumer happens before the save that should carry it.
- [ ]  Every service that changes state and publishes uses the outbox, not only some of them.
- [ ]  At least one test runs the real bus registration and the real outbox against a real database.
- [ ]  Every consumer the design relies on is registered by the host, not only by its test.
- [ ]  Retry and redelivery settings are tested, including the parts that need a scheduler.

The project's subject is how an architecture evolves, and it teaches that well; message delivery is a supporting part of it. That is exactly why its patterns get copied, so the one swapped pair of lines is worth knowing about. The same method on two other widely copied samples: [modular-monolith-with-ddd's outbox and inbox](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html) and [Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html). All 40 checks on one page: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Another review with the same method: [EshopModularMonoliths: a hand-written outbox processor, tested on PostgreSQL](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html).

On the consuming side, measured: [the MassTransit EF Core inbox and its duplicate detection window](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html).

Part of the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
