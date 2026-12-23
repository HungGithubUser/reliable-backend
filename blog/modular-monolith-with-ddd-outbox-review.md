# What I would change in modular-monolith-with-ddd's outbox and inbox before production

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-23
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html
- Summary: A reliability review of the outbox and inbox in kgrzybek/modular-monolith-with-ddd: the atomic outbox write is right, but a retry after a partial publish fails on the inbox primary key and stalls the module, one bad message blocks all behind it, and two instances process the same rows. With the fixes.

Duong Quang Hung · 16 December 2026 · Code read at commit [91c8ef2](https://github.com/kgrzybek/modular-monolith-with-ddd/tree/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8) · Method: [the reliability review checklist](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html)

[kgrzybek/modular-monolith-with-ddd](https://github.com/kgrzybek/modular-monolith-with-ddd) is one of the most starred .NET reference applications (over 14,000 stars), and for good reason: it is a carefully explained example of a modular monolith with Domain-Driven Design, with an outbox and an inbox per module for the communication between modules. Because so many teams copy its building blocks, I read its message-processing path the way I would in a paid [reliability review](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html): follow one event from the transaction that creates it to the module that consumes it, and ask what happens when something on the way fails, retries or runs twice.

The architecture holds up. Three details in the processing code are worth changing before you copy it into a production system, and one of them can stop a module's outbox for good. Everything below is from reading the code at commit [`91c8ef2`](https://github.com/kgrzybek/modular-monolith-with-ddd/tree/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8) (the latest, from April 2024); I did not run it against SQL Server, so read the scenarios as "what the code does", with the exact lines linked.

## What is already right

- **The outbox write is atomic.** [`UnitOfWork.CommitAsync`](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/BuildingBlocks/Infrastructure/UnitOfWork.cs#L23-L25) turns domain events into outbox rows and then calls `SaveChangesAsync`, so the state change and its events are saved in one transaction. This is the part most hand-rolled outboxes get wrong, and here it is right.
- **Each module has its own inbox.** An integration event is copied into the inbox of every subscribing module and processed there later, so one module's slow handler does not hold up the module that raised the event.
- **The relay reads unprocessed rows** (`WHERE ProcessedDate IS NULL`), not "rows newer than the last one", so it cannot [skip rows that commit late](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).
- **Jobs do not overlap within one process:** the Quartz jobs are marked [`[DisallowConcurrentExecution]`](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Meetings/Infrastructure/Configuration/Processing/Outbox/ProcessOutboxJob.cs#L5).

## 1. A retry after a partial publish fails on the inbox's primary key, forever

Follow `NewUserRegisteredIntegrationEvent`. The Registrations module's outbox processor picks up the row and publishes the notification; its handler [creates the integration event with the notification's id](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Registrations/Application/UserRegistrations/RegisterNewUser/NewUserRegisteredPublishEventHandler.cs#L18-L19) and puts it on the in-memory bus. Three modules subscribe to that event: Administration, Meetings and Payments. The bus calls them [one after another](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/BuildingBlocks/Infrastructure/EventBus/InMemoryEventBus.cs#L46-L54), and each one [inserts a row into its own inbox](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Meetings/Infrastructure/Configuration/EventsBus/IntegrationEventGenericHandler.cs#L25), with the event's id as the [primary key](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Database/CompanyName.MyMeetings.Database/Structure/meetings/Tables/InboxMessages.sql#L8). Only after all of that does the processor [mark the outbox row as processed](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Registrations/Infrastructure/Configuration/Processing/Outbox/ProcessOutboxCommandHandler.cs#L62-L64).

Now let the second insert fail: a deadlock victim, a timeout, a failover, or the process being stopped between the inserts or before the final update. Administration already has the row. The outbox row is still unprocessed, so two seconds later the job publishes it again, and Administration's insert fails with a primary key violation. It will fail the same way on every run: the id is stable by design, and nothing treats "already in my inbox" as success.

That would be one stuck event if the loop moved on, but it does not. The processor handles rows in order in a plain [`foreach`](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Registrations/Infrastructure/Configuration/Processing/Outbox/ProcessOutboxCommandHandler.cs#L55) without a try/catch, so the exception ends the run, and the next run starts with the same row, ordered first by `OccurredOn`. Every event that module raises afterwards waits behind it. The recurring processing commands skip the logging decorator (`IRecurringCommand`), so the only trace is what Quartz itself reports about a failed job run, every two seconds.

**The fix** is to make the inbox insert idempotent, which is what the stable id is for:

```sql
INSERT INTO [meetings].[InboxMessages] (Id, OccurredOn, Type, Data)
SELECT @Id, @OccurredOn, @Type, @Data
WHERE NOT EXISTS (SELECT 1 FROM [meetings].[InboxMessages] WITH (UPDLOCK, HOLDLOCK) WHERE Id = @Id);
```

Catching SQL Server error 2627 (and 2601) and treating it as success works too. Either way, a republish becomes a no-op for the modules that already have the event, and the outbox row can complete.

## 2. One failing message stops every message behind it

The same `foreach` has a second effect, independent of the inbox. Any exception from any notification handler, for example a deserialization error after a type was renamed, or an event type that no module subscribes to (the bus looks it up with [`_handlersDictionary[eventType]`](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/BuildingBlocks/Infrastructure/EventBus/InMemoryEventBus.cs#L46), which throws for a missing key), blocks the module's outbox until someone fixes the data by hand. The inbox processor has the same shape: it catches the exception only to write it to the console and rethrow it.

Blocking can be the right call when strict ordering matters more than progress. But it should be a decision, with a visible signal, not a side effect. The usual design, and the one I use in [reliable-orders](https://github.com/HungGithubUser/reliable-orders):

- Count attempts per message (an `Attempts` and `Error` column on the outbox and inbox tables), and back off between them.
- After a few attempts, park the message instead of retrying it forever, and keep processing the others. If per-entity order matters, park the later messages of the same entity behind it, and only those. Details: [Retries and dead letters in .NET](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).
- Alert on the age of the oldest unprocessed row, so a stall is found in minutes, not when a user notices.

## 3. Two instances process the same rows

`[DisallowConcurrentExecution]` only holds within one scheduler, and the scheduler is created with Quartz's defaults, which means the in-memory job store, not a clustered one ([QuartzStartup.cs](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Meetings/Infrastructure/Configuration/Quartz/QuartzStartup.cs#L23)). Run two instances of the monolith, during a rolling deploy if nothing else, and both read the same unprocessed rows and publish them. With the idempotent inbox insert from point 1, a duplicate publish is harmless for module-to-module events; without it, it is point 1 again. For handlers with external side effects, run the processor in one instance only, use Quartz clustering, or claim rows in the query:

```sql
SELECT TOP (100) Id, Type, Data
FROM [meetings].[OutboxMessages] WITH (UPDLOCK, READPAST, ROWLOCK)
WHERE ProcessedDate IS NULL
ORDER BY OccurredOn;
```

inside a transaction that also sets `ProcessedDate`. The `TOP (100)` fixes a smaller issue on the way: today each run loads every unprocessed row into memory, which after an outage can be a lot of rows at once.

## Smaller notes

- Processed outbox and inbox rows are never deleted by the application (only by the tests and a manual clear script), so the tables grow without limit. A daily job that deletes processed rows older than a few days (longer than any redelivery window) is enough.
- The inbox processor resolves message types with `GetAssemblies().SingleOrDefault(...)` by name. A type that moved assembly throws a `NullReferenceException`, which then blocks the inbox as in point 2.

## The checklist this comes from

- [ ]  Every consumer of a stable message id treats "already have it" as success.
- [ ]  One failing message cannot block unrelated messages, and a blocked one is visible within minutes.
- [ ]  The relay is safe with two instances running, or provably runs as one.
- [ ]  The relay reads a bounded batch.
- [ ]  Processed rows are cleaned up.

None of this takes away from what the repository teaches; its focus is architecture and DDD, and it does that well. It is a reminder that the processing loop around an outbox is where reference code and production code part ways. The same method on a MassTransit-based sample, with a bug reproduced in a test: [Publish after SaveChanges in evolutionary-architecture-by-example](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html). The same method applied to Microsoft's eShop: [Four ways a .NET RabbitMQ app loses or duplicates messages, shown on Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html). All 40 checks on one page: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Another review with the same method: [EshopModularMonoliths: a hand-written outbox processor, tested on PostgreSQL](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
