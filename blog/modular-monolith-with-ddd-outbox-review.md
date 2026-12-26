# What I would change in modular-monolith-with-ddd's outbox and inbox before production

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html
- Summary: A retry after a partial publish fails on the inbox primary key and stops the module's outbox. Three problems found by reading the code, with fixes.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Code read at commit [91c8ef2](https://github.com/kgrzybek/modular-monolith-with-ddd/tree/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8) · Method: [the reliability review checklist](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html)

Did you copy the outbox and inbox from [kgrzybek/modular-monolith-with-ddd](https://github.com/kgrzybek/modular-monolith-with-ddd), or write a similar loop yourself? Check three things in your own code. I found them by reading the project, not by running it:

- **The inbox insert is a plain `INSERT`.** After a partial publish, the retry hits the primary key, and the module's outbox stops for good. [Fix: insert only if the id is not there yet](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html#inbox).
- **The outbox loop has no try/catch per message.** (The project's internal-commands loop does this well: it retries, records the error and moves on.) One bad message blocks every message behind it. [Fix: count attempts and park it](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html#loop).
- **Nothing claims a row before it is published.** Two running instances publish the same rows. [Fix: claim rows, or run one processor](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html#instances).

The project is one of the most starred .NET reference applications (over 14,000 stars), and for good reason. It is a carefully explained modular monolith with Domain-Driven Design, and I am thankful that it is public. Nobody ordered this review. The architecture holds up. These three are details in the processing code, to change before you copy it into production.

**I did not run the project.** I read the code at commit [`91c8ef2`](https://github.com/kgrzybek/modular-monolith-with-ddd/tree/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8) and did not run it against SQL Server, so read the scenarios as "what the code does", with the exact lines linked. The inbox insert was not run either. The claim query and its index in point 3 were run on SQL Server 2022, on a table of the same shape. The commit is from April 2024 and was still the newest on the main branch on 23 December 2026.

## 1. A retry after a partial publish fails on the inbox's primary key, forever

### The normal path

Follow `NewUserRegisteredIntegrationEvent`. The Registrations module's outbox processor picks up the row and publishes the notification; its handler [creates the integration event with the notification's id](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Registrations/Application/UserRegistrations/RegisterNewUser/NewUserRegisteredPublishEventHandler.cs#L18-L19) and puts it on the in-memory bus.

(At this commit the API starts the Registrations module but does not register `IRegistrationsModule`, which the registration endpoint needs. So a call to that endpoint cannot start this event; [open pull request #361](https://github.com/kgrzybek/modular-monolith-with-ddd/pull/361) adds the registration. I use the event because it has the most subscribers. `MeetingGroupProposalAcceptedIntegrationEvent`, with two, takes the same path from the Administration module.)

Three modules subscribe to `NewUserRegisteredIntegrationEvent`: Meetings, Administration and Payments, in that order. The bus calls them [one after another](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/BuildingBlocks/Infrastructure/EventBus/InMemoryEventBus.cs#L46-L54), and each one [inserts a row into its own inbox](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Meetings/Infrastructure/Configuration/EventsBus/IntegrationEventGenericHandler.cs#L25), with the event's id as the [primary key](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Database/CompanyName.MyMeetings.Database/Structure/meetings/Tables/InboxMessages.sql#L8). Only after all of that does the processor [mark the outbox row as processed](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Registrations/Infrastructure/Configuration/Processing/Outbox/ProcessOutboxCommandHandler.cs#L62-L64).

### The path that gets stuck

Now let the second insert fail: a deadlock victim, a timeout, a failover, or the process stopped between the inserts. Say Meetings already has the row. The outbox row is still unprocessed, so two seconds later the job publishes it again, and the insert for Meetings fails with a primary key violation. It will fail the same way on every run: the id is stable by design, and nothing treats "already in my inbox" as success. Being stopped after all the inserts but before the final update ends the same way.

That would be one stuck event if the loop moved on, but it does not. The processor handles rows in order in a plain [`foreach`](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Registrations/Infrastructure/Configuration/Processing/Outbox/ProcessOutboxCommandHandler.cs#L55) without a try/catch, so the exception ends the run, and the next run starts with the same row, ordered first by `OccurredOn`. Every event that module raises afterwards waits behind it.

The recurring processing commands skip the logging decorator (`IRecurringCommand`), so the only trace of the error is what Quartz itself reports about a failed job run, every two seconds.

### The fix: an idempotent inbox insert

This is what the stable id is for. The sample is for the Meetings module; every subscribing module has its own copy of the handler and needs the same change:

```sql
INSERT INTO [meetings].[InboxMessages] (Id, OccurredOn, Type, Data)
SELECT @Id, @OccurredOn, @Type, @Data
WHERE NOT EXISTS (SELECT 1 FROM [meetings].[InboxMessages] WITH (UPDLOCK, HOLDLOCK) WHERE Id = @Id);
```

Catching SQL Server error 2627 (and 2601) and treating it as success works too. Either way, a republish becomes a no-op for the modules that already have the event, and the outbox row can complete.

**This covers the inbox only.** A retry runs every handler of the notification again, not only the one that publishes. For this event, [another handler queues the confirmation email under a new `Guid`](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Registrations/Application/UserRegistrations/RegisterNewUser/NewUserRegisteredEnqueueEmailConfirmationHandler.cs#L18-L19) each time. So the email can be created more than once, and while the row is stuck, possibly on every run. (The sample's email sender only writes a row to a table; with a real one, the user gets them all.) Derive that `Guid` from the notification's id too, and make that insert idempotent as well.

## 2. One failing message stops every message behind it

The same `foreach` has a second effect, independent of the inbox. An exception that comes back on every run blocks the module's outbox until someone fixes the code or the data. One example is an event type that no module subscribes to (the bus looks it up with [`_handlersDictionary[eventType]`](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/BuildingBlocks/Infrastructure/EventBus/InMemoryEventBus.cs#L46), which throws for a missing key). Renaming a notification class is not such a case: the outbox stores a mapped name, and a check at startup finds a missing mapping.

The inbox processor has the same shape: around the handler call it catches the exception only to write it to the console and rethrow it.

Blocking can be the right call when strict ordering matters more than progress. But it should be a decision, with a visible signal, not a side effect. The usual design is below. In [reliable-orders](https://github.com/HungGithubUser/reliable-orders) the consumer works this way; its outbox relay parks only a message that Kafka refuses as too large, and at any other failure it stops and keeps trying:

- Count attempts per message (an `Attempts` and `Error` column on the outbox and inbox tables), and back off between them.
- After a few attempts, park the message instead of retrying it forever, and keep processing the others. If per-entity order matters, park the later messages of the same entity behind it, and only those. Details: [Retries and dead letters in .NET](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).
- Alert on the age of the oldest unprocessed row, so a stall is found in minutes, not when a user notices.

## 3. Two instances process the same rows

`[DisallowConcurrentExecution]` only holds within one scheduler, and the scheduler is created with Quartz's defaults, which means the in-memory job store, not a clustered one ([QuartzStartup.cs](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Meetings/Infrastructure/Configuration/Quartz/QuartzStartup.cs#L23)). Run two instances of the monolith, during a rolling deploy if nothing else, and both read the same unprocessed rows and publish them.

With the idempotent inbox insert from point 1, a duplicate publish is harmless for module-to-module events; without it, the slower instance fails on the insert. For other handlers, such as the email one, run the processor in one instance only, use Quartz clustering, or claim rows in the query (the inbox processor needs the same; the internal commands need another way, see below the query):

```sql
SELECT TOP (100) Id, Type, Data
FROM [meetings].[OutboxMessages] WITH (INDEX(IX_OutboxMessages_Waiting), UPDLOCK, READPAST, ROWLOCK)
WHERE ProcessedDate IS NULL
ORDER BY OccurredOn;
```

Create this index first, on each table you claim from; the project has only the primary key:

```sql
CREATE INDEX IX_OutboxMessages_Waiting
ON [meetings].[OutboxMessages] (OccurredOn)
WHERE ProcessedDate IS NULL;
```

Without the index, SQL Server reads and locks every waiting row to find the oldest 100. We tested this on SQL Server 2022 with a table of the same shape. With 6,000 and 10,000 waiting rows the locks became one lock on the whole table, and an insert of a new event timed out after 5 seconds. With 1,000 rows inserts worked, but a second instance found none of the waiting rows free. With the index named in the query, the claim locked only its 100 rows, inserts worked, and a second instance got the next 100. Name the index as shown: with 1,000 and 3,000 waiting rows SQL Server did not use it on its own.

Run this inside a transaction that also sets `ProcessedDate`, and commit only after publishing. In this project that takes one more change: some handlers use the same connection as the processor. The one that queues the email does, through [`CommandsScheduler`](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Registrations/Infrastructure/Configuration/Processing/InternalCommands/CommandsScheduler.cs), and so does [the one that counts comment likes](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Meetings/Application/MeetingComments/MeetingCommentLikedNotificationHandler.cs). SqlClient refuses a command without the transaction while one is open, so pass the transaction to all of them. Do not use this claim for the internal commands: each command [marks its own row as processed](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Meetings/Infrastructure/Configuration/Processing/UnitOfWorkCommandHandlerDecorator.cs) on another connection, and would wait for the claim's lock until it times out. Run that processor in one instance. Catch a failing message inside the loop, save its attempt count, and still commit. Otherwise one bad message rolls back the whole batch on every run, its attempt count included. If the transaction does roll back, the whole batch is published again, so the handlers still have to be safe to repeat. Two instances can then publish at the same time, so events can go out in a different order. If order matters, run one processor.

The `TOP (100)` fixes a smaller issue on the way: today each run loads every unprocessed row into memory, which after an outage can be a lot of rows at once.

## What the project already does right

- **The outbox write is atomic.** [`UnitOfWork.CommitAsync`](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/BuildingBlocks/Infrastructure/UnitOfWork.cs#L23-L25) turns domain events into outbox rows and then calls `SaveChangesAsync`, so the state change and its events are saved in one transaction. This is the part most hand-rolled outboxes get wrong, and here it is right.
- **Each module has its own inbox.** An integration event is copied into the inbox of every subscribing module and processed there later, so one module's slow handler does not hold up the module that raised the event.
- **The relay reads unprocessed rows** (`WHERE ProcessedDate IS NULL`), not "rows newer than the last one", so it cannot [skip rows that commit late](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).
- **The processing jobs do not overlap within one process:** the outbox, inbox and internal-command jobs are marked [`[DisallowConcurrentExecution]`](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Meetings/Infrastructure/Configuration/Processing/Outbox/ProcessOutboxJob.cs#L5).

## Smaller notes

- Processed outbox and inbox rows are never deleted by the application (only by the tests and a manual clear script), so the tables grow without limit. A daily job that deletes processed rows older than a few days (longer than any redelivery window) is enough.
- The inbox processor resolves message types with `GetAssemblies().SingleOrDefault(...)` by name. If no loaded assembly matches the stored name, for example after a rename, this throws a `NullReferenceException`, which then blocks the inbox as in point 2.

## The checklist this comes from

- [ ]  Every consumer of a stable message id treats "already have it" as success.
- [ ]  One failing message cannot block unrelated messages, and a blocked one is visible within minutes.
- [ ]  The relay is safe with two instances running, or provably runs as one.
- [ ]  The relay reads a bounded batch.
- [ ]  Processed rows are cleaned up.

None of this takes away from what the repository teaches. Its focus is architecture and DDD, it does that well, and its README promises at-least-once delivery, not exactly-once. It is a reminder that the processing loop around an outbox is where reference code and production code part ways. The same method on a MassTransit-based sample, with a bug reproduced in a test: [Publish after SaveChanges in evolutionary-architecture-by-example](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html). The same method applied to Microsoft's eShop: [Four ways a .NET RabbitMQ app loses or duplicates messages, shown on Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html). All 40 checks on one page: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Another review with the same method: [EshopModularMonoliths: a hand-written outbox processor, tested on PostgreSQL](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html).

Written with AI tools.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
