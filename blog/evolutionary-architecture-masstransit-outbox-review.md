# A MassTransit outbox bug worth checking for: Publish after SaveChanges, found in evolutionary-architecture-by-example

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-25
- Tested: Tested on 8.3.2 and 8.5.13
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html
- Summary: With UseBusOutbox(), a Publish after SaveChangesAsync outside a consumer is dropped with no error. Publish first, then save. Tested on 8.3.2 and 8.5.13.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Code read at commit [441a7cd](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/tree/441a7cd94d3acfbac7d210a95ea8e78429fc9f47) · Finding 1 reproduced with [a test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/BusOutboxPublishOrderTests.cs) on MassTransit 8.3.2 and 8.5.13

You use MassTransit's Entity Framework outbox with `UseBusOutbox()`, and an event never arrives. No exception, no log line. Look for this order in code that runs outside a consumer, such as an HTTP endpoint:

- **The bug:** `SaveChangesAsync` first, `Publish` after it. The message is dropped without an error.
- **The fix:** `Publish` first, then `SaveChangesAsync`. The message is then saved in the same transaction. [Both versions in code](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html#fix).

**Is your order already right?** A new scope, `IBus` or a second DbContext can also skip the outbox. [See the other causes, each with a test](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html#other-ways).

The same review gave three more points to check in your own code:

- **[A consumer that only its test registers](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html#the-offers-consumer-is-only-registered-in-its-test):** in the running application, nothing would handle the event.
- **[A service that commits and then publishes without an outbox](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html#the-contracts-service-publishes-without-an-outbox):** a crash in between loses the event.
- **[Slow redeliveries without a scheduler](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html#redelivery):** only the quick retries run, so a longer outage sends messages to the error queue.

I found all four in [evolutionary-architecture-by-example](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example), a well-loved .NET reference (over 3,500 stars). It takes one fitness-club application from a simple monolith to modules, an extracted microservice and tactical DDD, one chapter at a time. I am thankful for it: the consumer side is a good example to copy, and the code is clear enough to review from the outside.

**What I tested and what I only read:** the first point, `Publish` after `SaveChangesAsync`, is reproduced in a test on PostgreSQL, and the retry order in point 4 was run in a small program of my own. Points 2 and 3 come from reading Chapter 4, the latest, at commit [`441a7cd`](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/tree/441a7cd94d3acfbac7d210a95ea8e78429fc9f47). I read it the way I would in a paid [reliability review](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html), but nobody ordered this one, and I did not run the whole application. On 24 December 2026 that was still the newest commit, so the links below show the current code. I reported the bug to the project in [issue 258](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/issues/258).

## 1. Published after SaveChanges, the event is dropped (reproduced)

The Passes module turns on the *bus* outbox too ([`UseBusOutbox()`](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Passes/Fitnet.Passes.Api/Common/EventBus/Outbox/OutboxExtensions.cs#L11)), which covers messages published outside a consumer, such as from an HTTP endpoint. The endpoint that marks a pass as expired does this ([source](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Passes/Fitnet.Passes.Api/MarkPassAsExpired/MarkPassAsExpiredEndpoint.cs#L28-L31)):

```csharp
pass.MarkAsExpired(timeProvider.GetUtcNow());
await persistence.SaveChangesAsync(cancellationToken);
var passExpiredEvent = PassExpiredEvent.Create(pass.Id, pass.CustomerId, timeProvider.GetUtcNow());
await publishEndpoint.Publish(passExpiredEvent, cancellationToken);
```

With the bus outbox, `Publish` does not send anything. It [adds an `OutboxMessage` entity to the DbContext](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/EntityFrameworkScopedBusContext.cs#L59-L82), and the message only exists once a `SaveChangesAsync` stores it. Here that save has already happened, nothing saves afterwards, and the request scope ends. The pass is marked expired, the endpoint returns 204, and `PassExpiredEvent` is never stored or sent.

**The fix** is to swap two lines, so the message joins the same transaction:

```csharp
pass.MarkAsExpired(timeProvider.GetUtcNow());
await publishEndpoint.Publish(PassExpiredEvent.Create(pass.Id, pass.CustomerId, timeProvider.GetUtcNow()), cancellationToken);
await persistence.SaveChangesAsync(cancellationToken);
```

Search your own code for this order: with the bus outbox on, every `Publish` or `Send` outside a consumer has to come before the save. Use the `IPublishEndpoint` or `ISendEndpointProvider` [from the same scope](https://masstransit.massient.com/configuration/middleware/outbox) as the DbContext. A publish on the singleton `IBus` does not go through this outbox at all.

### The test

I reproduced the bug with a [small test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/BusOutboxPublishOrderTests.cs) against real PostgreSQL (Testcontainers) and MassTransit's EF outbox with `UseBusOutbox()`, run on both **MassTransit 8.3.2, the version the project uses**, and 8.5.13. The test project in the repository pins 8.5.13; the 8.3.2 run was the same test with the MassTransit packages set to 8.3.2:

- `Publish`, then `SaveChangesAsync`: the consumer receives the message in about a second.
- `SaveChangesAsync`, then `Publish`: after 15 seconds (longer than the outbox delivery service's 10-second default query delay) the consumer has received nothing, the state change is in the database, and the outbox table holds **0** messages.

### Why the project's own test passes

The integration tests replace the application's whole MassTransit setup with [`AddMassTransitTestHarness`](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet.Common/Fitnet.Common.IntegrationTestsToolbox/TestEngine/EventBus/EventBusExtensions.cs#L21), which has no outbox, so `Publish` goes straight to the harness and the "event was published" assertion holds. A test that replaces the outbox cannot find outbox bugs. Keep the real outbox in at least one test, with a real database, as above.

### Other ways the outbox is skipped

The order of the two lines is one way. I ran the others on MassTransit 8.5.13 with PostgreSQL 17 and RabbitMQ 4.1, each five times with a commit and five times with a rollback ([each case is now a test in the repository](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/MassTransitOutbox.Tests/SkippedOutbox)). `Publish` never threw. Look for the symptom you have.

**The data is saved, but no message is sent:**

- **`IPublishEndpoint` from a new scope**, also inside an [EF Core interceptor](https://github.com/MassTransit/MassTransit/discussions/5911), or a context from `IDbContextFactory`. Take both from the same scope. (If the new scope saves its own context, the message is sent even when your transaction rolls back.)
- **Save, publish, then commit your own transaction.** Publish, save, commit.
- **`UseBusOutbox()` for two DbContexts.** The one registered first loses its messages. With the default settings, those of the other one can stay in the table unsent. The log often shows "ProcessMessageBatch faulted", but not always, so a clean log proves nothing. Use it for one DbContext only.

**The transaction is rolled back, but the message is sent:**

- **`IBus`.** Use `IPublishEndpoint`.
- **A second bus (MultiBus).** The outbox [does not work with it](https://github.com/MassTransit/MassTransit/issues/4934) on version 8 ([9.1 added support](https://masstransit.massient.com/reference/change-log/#version-91)). Publish on the default bus.

**The consumer fails, but every attempt sends a message:**

- **The endpoint has no `UseEntityFrameworkOutbox`.** The bus outbox does not cover consumers, and `AddConfigureEndpointsCallback` does not reach a `ReceiveEndpoint` you write yourself. Set it on every endpoint that publishes.
- **`e.Handler<T>`, or `IBus` in a consumer**, even with the outbox on the endpoint. Use a consumer class with `IPublishEndpoint`.
- **A [scoped filter](https://github.com/MassTransit/MassTransit/issues/5829) or an interceptor that takes `IPublishEndpoint` before the outbox starts.** Add the filter on the endpoint, after the outbox. In the interceptor, resolve it only when there is an event to publish.

### A check for your own tests

This interceptor records what each transaction tries to save. In my runs the check failed for every case above and passed for every correct set-up:

```csharp
using System.Collections.Concurrent;
using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

public sealed class OutboxRecorder : SaveChangesInterceptor
{
    readonly ConcurrentDictionary<object, ConcurrentQueue<object>> _saves = new();

    public bool SavedTogether<TEntity, TMessage>() where TMessage : class => _saves.Values.Any(s =>
        s.OfType<TEntity>().Any() &&
        s.OfType<OutboxMessage>().Any(m => m.MessageType.Split(';').Contains(MessageUrn.ForTypeString<TMessage>())));

    public override InterceptionResult<int> SavingChanges(DbContextEventData e, InterceptionResult<int> result)
    {
        Record(e.Context!);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData e, InterceptionResult<int> result, CancellationToken ct = default)
    {
        Record(e.Context!);
        return new(result);
    }

    void Record(DbContext db)
    {
        // No open transaction: this save is its own transaction.
        object transaction = db.Database.CurrentTransaction?.TransactionId ?? new object();
        foreach (var entry in db.ChangeTracker.Entries().Where(x => x.State != EntityState.Unchanged))
            _saves.GetOrAdd(transaction, _ => new()).Enqueue(entry.Entity);
    }
}
```

In the test (EF Core 9 or later):

```csharp
// After the application's own registration, with a new recorder for every test:
var recorder = new OutboxRecorder();
services.ConfigureDbContext<ShopDb>(o => o.AddInterceptors(recorder));

// Call the endpoint, or let the consumer finish, then:
Assert.True(recorder.SavedTogether<Order, OrderPlaced>());
```

Use the application's real MassTransit registration and a real database, not `AddMassTransitTestHarness`. Know its limits:

- **It can pass wrongly** when a transaction is rolled back or retried, because it records before the save, or when tests share a recorder.
- **It can fail wrongly** with several saves in a `TransactionScope`, or when an interceptor added in `OnConfiguring` publishes.
- **It covers only** the paths your tests run, and the entity and message you name.

## What the project already does right

- **The Passes consumer uses the consumer outbox and inbox.** [`UseEntityFrameworkOutbox<PassesPersistence>`](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Passes/Fitnet.Passes.Api/RegisterPass/ContractSignedEventConsumerDefinition.cs#L20) on the receive endpoint means MassTransit [opens a transaction, runs the consumer, saves and commits](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/EntityFrameworkOutboxContextFactory.cs#L47-L104), with an inbox row per message. The new pass and the `PassRegisteredEvent` the consumer publishes are stored together, and a redelivered `ContractSignedEvent` is recognised as a duplicate. In a consumer like this one, publishing after your own `SaveChangesAsync` is fine, because the middleware saves again.
- **The outbox tables live in the module's own DbContext**, so the state change and its messages share one transaction.

## 2. The Offers consumer is only registered in its test

Read, not run. `PassExpiredEvent` is meant to reach [PassExpiredEventConsumer](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Offers/Fitnet.Offers.Api/Prepare/PassExpiredEventConsumer.cs#L8) in the Offers module, which prepares an offer for the customer. But the monolith has one MassTransit registration, in the Passes module, and it [adds consumers from the Passes assembly only](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Passes/Fitnet.Passes.Api/Common/EventBus/EventBusModule.cs#L20). `AddOffers` registers data access and the mediator, no consumers. The [Offers test registers the consumer itself](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Offers/Tests/Fitnet.Offers.IntegrationTests/Prepare/PrepareOfferTests.cs#L19), so it passes. So even with point 1 fixed, I would expect no queue for this consumer and no offers in the running application. A test that boots the host's real bus registration and asserts which consumers it has would catch this class of bug.

**The fix** (not tested): add the Offers consumer to the one existing registration, for example by letting each module hand its consumers to the host. A second `AddMassTransit` call in the Offers module does not work: MassTransit [allows one per container and throws](https://github.com/MassTransit/MassTransit/blob/v8.3.2/src/MassTransit/Configuration/DependencyInjection/DependencyInjectionRegistrationExtensions.cs#L30-L34).

The consumer also [saves the offer and then publishes directly](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Offers/Fitnet.Offers.Api/Prepare/PassExpiredEventConsumer.cs#L18-L21), without the outbox the Passes consumer uses. If the publish fails, the offer is stored without its event, and running the consumer again stores a second offer. The `UseEntityFrameworkOutbox` setup of the Passes consumer fixes both the lost event and the duplicate.

Offers has its own DbContext, so it needs its own `AddEntityFrameworkOutbox` registration and its own inbox and outbox tables. Leave `UseBusOutbox()` out of that second registration: the last one wins, so the Passes endpoint would lose its events ([tested in a small program](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html#other-ways), not in this project). MassTransit's maintainer calls [two registrations unsupported](https://github.com/MassTransit/MassTransit/issues/6152) on version 8; version 9.2 [added support](https://masstransit.massient.com/reference/change-log/#version-92). In my test they worked with the bus outbox on only one of them and `UsePostgres(enableSchemaCaching: false)` on both. With the default, and the tables in different schemas, only the module whose consumer ran first after the start worked. The other one saved nothing and sent nothing, and its messages went to the `_error` queue.

## 3. The Contracts service publishes without an outbox

Read, not run. The extracted Contracts microservice signs a contract by [committing, then publishing `ContractSignedEvent`](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet.Contracts/Src/Fitnet.Contracts.Application/SignContract/SignContractCommandHandler.cs#L20-L25) straight to RabbitMQ; its [MassTransit setup](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet.Contracts/Src/Fitnet.Contracts.Infrastructure/EventBus/EventBusModule.cs#L15) has no outbox. If the publish fails or the process stops between the two lines, the contract is signed but the customer never gets a pass: the whole Passes flow starts from this event. This is the classic dual write the [outbox pattern](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) exists for, and the project's own [decision record 22](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Docs/ArchitectureDecisionLog/0022-introducing-inbox-outbox-pattern-for-reliability-contracts-and-passes.adoc) chooses that pattern for exactly this link. The Passes module already shows the setup. The Contracts service needs the same: the outbox tables in its own database, `UseBusOutbox()`, and `Publish` before the first save. In this handler the first save is inside `bindingContractsRepository.AddAsync`, not `CommitAsync`, so publish before that line.

## 4. The slow redeliveries do not run, and adding a scheduler alone is not enough

The Passes consumer has two layers of retries: three quick ones, one second apart, then redelivery after 5 minutes, 3 hours, 8 hours and 1 day ([definition](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Passes/Fitnet.Passes.Api/RegisterPass/ContractSignedEventConsumerDefinition.cs#L11-L19)). That is a good plan for a database outage. Two things stop it from working:

- **No scheduler.** `UseScheduledRedelivery` reschedules through a [message scheduler](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Contexts/Context/ScheduleMessageRedeliveryContext.cs#L28), and I found none configured (no delayed-exchange or other scheduler in the bus setup or the Aspire host). It needs a scheduler such as Quartz. `UseDelayedRedelivery` needs none, but in v8 on RabbitMQ it needs the delayed-exchange plugin, which is archived.
- **The order.** `UseMessageRetry` stands before `UseScheduledRedelivery`. The first one is the outer one, so the redelivery takes the exception before the quick retries see it.

I ran both settings in this order, with short delays (4 s and 5 s) and a consumer that always throws. This was a small program on MassTransit's in-memory transport, not RabbitMQ and not the project's code. The results were the same on 8.3.2 and 8.5.13:

- **No scheduler, as in the project:** 4 attempts in about 3 seconds, and no redelivery.
- **With a scheduler, same order:** 1 attempt, then one per redelivery. No quick retries.
- **With a scheduler, `UseScheduledRedelivery` first:** 4 attempts, then 4 more for each redelivery. This is what you want.

So as it stands, I would expect a database outage longer than a few seconds to send messages to the error queue. Add a scheduler and swap the two calls. Which RabbitMQ versions the plugin still supports, and the same order effect on RabbitMQ: [poison messages in MassTransit](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html).

## Smaller note

- **The duplicate window is 30 seconds** ([source](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example/blob/441a7cd94d3acfbac7d210a95ea8e78429fc9f47/Chapter-4-applying-tactical-domain-driven-design/Fitnet/Src/Passes/Fitnet.Passes.Api/Common/EventBus/Outbox/OutboxExtensions.cs#L12)), down from MassTransit's [default of 30 minutes](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/Configuration/Configuration/EntityFrameworkOutboxConfigurator.cs#L31). Inbox rows are cleaned up after it, so a duplicate that arrives later is processed again. Fine if duplicates only come from fast redeliveries; for anything slower, set it to [the longest time a copy can still arrive](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html#todo) (30 minutes is short for a replay from `_error`), or make the consumer itself idempotent.

## The checklist this comes from

- [ ]  With an outbox, every publish outside a consumer happens before the save that should carry it.
- [ ]  Every service that changes state and publishes uses the outbox, not only some of them.
- [ ]  At least one test runs the real bus registration and the real outbox against a real database.
- [ ]  Every consumer the design relies on is registered by the host, not only by its test.
- [ ]  Retry and redelivery settings are tested, including the parts that need a scheduler.

The project's subject is how an architecture evolves, and it teaches that well; message delivery is a supporting part of it. Its patterns get copied because it is good, so the one swapped pair of lines is worth knowing about. The same method on two other widely copied samples: [modular-monolith-with-ddd's outbox and inbox](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html) and [Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html). All 40 checks on one page: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Another review with the same method: [EshopModularMonoliths: a hand-written outbox processor, tested on PostgreSQL](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html).

On the consuming side, measured: [the MassTransit EF Core inbox and its duplicate detection window](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html).

Part of the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
