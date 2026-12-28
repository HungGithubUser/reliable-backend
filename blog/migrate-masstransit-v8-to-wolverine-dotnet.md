# Migrate from MassTransit v8 to Wolverine: queued messages and the outbox

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/migrate-masstransit-v8-to-wolverine-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-28
- Tested: Measured with these tests
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/migrate-masstransit-v8-to-wolverine-dotnet.html
- Summary: A checklist for the day you move a .NET service from MassTransit v8 to Wolverine on RabbitMQ and PostgreSQL: the commands, the SQL and the way back.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 28 December 2026 · Measured with [these tests](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/MassTransitSwitch.Tests)

When you deploy the new service, MassTransit can still have work in four places. **Wolverine takes over two of them: the queue and the delayed messages. Rows in `OutboxMessage` and messages in `_error` stay where they are, and nothing reports it.**

So empty all four while v8 still runs, then switch. In a test, that order handled every message once.

The commands below come from that test: MassTransit 8.5.13, Wolverine 7.4.3, RabbitMQ 4.1 with the delayed-exchange plugin, PostgreSQL 17. The queue is called `orders`. Replace the names, repeat the steps for each queue of the service, and rehearse on a copy first. For changing the code itself, use the [Wolverine migration guide](https://wolverinefx.net/guide/migrating-to-wolverine.html).

**Do you have to leave v8?** No. [The last day of its support is 31 December 2026](https://massient.com/), but it stays available under its open-source license. Buying v9 is a normal choice too: you keep the library you know, and organizations with less than $1 million in yearly revenue [may qualify for a free license](https://massient.com/) (read on 25 December 2026). This page is for teams that have chosen Wolverine. Still choosing? [Compare staying, v9, the free forks and other libraries](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html#v8).

## In the week before

**1. See how the queue was declared.** `rabbitmqctl` runs on the broker. If you use a virtual host, add `-p NAME`.

```
rabbitmqctl list_queues name type arguments
```

The v8 queue in the test had no `x-dead-letter-exchange`. Wolverine declares its queues with one by default, RabbitMQ refuses to change an existing queue, and the new service does not start.

**2. Configure Wolverine for a queue that MassTransit made.** Wolverine 7 needs .NET 10 or later. The code uses the packages `WolverineFx.RabbitMQ` and `WolverineFx.Postgresql`, and the namespaces `Wolverine`, `Wolverine.RabbitMQ` and `Wolverine.Postgresql`. It creates its own tables at the first start, so its database user must be allowed to create a schema; without that right it did not start.

```
builder.UseWolverine(options =>
{
    options.PersistMessagesWithPostgresql(connectionString, "wolverine");

    options.UseRabbitMq(new Uri(rabbitMqUri))
        .AutoProvision()
        .CustomizeDeadLetterQueueing(       // the v8 queue has no dead-letter exchange
            new DeadLetterQueue("orders-dead-letters", DeadLetterQueueMode.InteropFriendly));

    options.ListenToRabbitQueue("orders")
        .UseDurableInbox()
        .DefaultIncomingMessage<OrderPlaced>()
        .UseMassTransitInterop();           // without it: empty messages, no error
});
```

**Use this only for a queue with one message type.** Wolverine [cannot read the type from a MassTransit message](https://wolverinefx.net/tutorials/interop#interop-with-masstransit), so it treats everything in this queue as `OrderPlaced`. A message of another type would reach the wrong handler, with empty fields (from the documentation and the source, not tested). Give each type its own queue while you are still on v8, or leave that service on v8 for now.

This code only receives. If the new service also publishes to services on v8, [set `UseMassTransitInterop()` there too](https://wolverinefx.net/guide/messaging/transports/rabbitmq/interoperability.html) (not tested). Its documentation also says to keep a queue with this setting for MassTransit messages only. So if a service on Wolverine, this one included, sends `OrderPlaced` too, give those messages another queue (not tested).

Try it with a real v8 message, not one that you typed yourself. The interop reads MassTransit's standard envelope, [not raw JSON](https://wolverinefx.net/guide/messaging/transports/rabbitmq/interoperability.html).

**3. Generate the handler code before you deploy.** Without this, the service starts on your laptop and not in production. Wolverine 7 compiles its handler code at startup only when the environment is `Development`. In every other one, staging too, it [expects code that was generated in the build](https://wolverinefx.net/guide/migration#deploying-7-0-to-production).

```
# without this package it does not start in Development either
dotnet add package WolverineFx.RuntimeCompilation --version 7.4.3

# writes Internal/Generated; run it before dotnet publish
dotnet run -- codegen write
```

The second command needs `return await app.RunJasperFxCommands(args);` as the last line of `Program.cs`, in place of `app.Run();`, and `using JasperFx;` at the top. Then start the published service on the copy with `DOTNET_ENVIRONMENT=Production`.

**4. Move your alert.** After the switch, a message that fails is not in `orders_error`. With the durable inbox from step 2 it is not in `orders-dead-letters` either, but a row in PostgreSQL:

```
select message_type, exception_type, exception_message
from wolverine.wolverine_dead_letters;
```

**5. Fix what is in `_error`.** Find out why those messages failed and deploy the fix on v8. Otherwise they fail again on the day.

In the same deploy, give v8 enough time to stop: the shutdown timeout of the host (`HostOptions.ShutdownTimeout`) and, in Kubernetes, `terminationGracePeriodSeconds` must be longer than your slowest handler. In the test, no row was left in `OutboxMessage` then.

**6. Leave RabbitMQ on its version until the switch is done.** RabbitMQ 4.3 [refuses a kind of temporary queue](https://github.com/rabbitmq/rabbitmq-server/releases/tag/v4.3.0) that MassTransit made before 8.3.5. This matters if a service sets `AutoStart = true`, uses a request client or has a temporary endpoint. With `AutoStart`, 8.2.4 and 8.3.4 sent no outbox row on 4.3: the API still answered 200, and only the health check said `Unhealthy`. 8.3.5 and 8.5.13 worked.

## On the day

**1. Stop what publishes, and leave v8 running.** Stop the web requests and jobs that write to this service's `OutboxMessage`. If they run in the same process as the consumers, block the requests, not the process: v8 must keep its consumers and its outbox delivery.

Another team's service can go on publishing. v8 handles its messages until you stop v8. Later ones wait in the queue for Wolverine.

**2. Move `_error` back to the queue.** This needs the shovel plugin (`rabbitmq-plugins enable rabbitmq_shovel`). It moves what is there now, then removes itself:

```
rabbitmqctl set_parameter shovel orders-error-back '{
  "src-protocol": "amqp091",  "src-uri": "amqp://",  "src-queue": "orders_error",
  "src-delete-after": "queue-length",
  "dest-protocol": "amqp091", "dest-uri": "amqp://", "dest-queue": "orders"}'
```

With a virtual host, `-p NAME` is not enough: also write `amqp:///NAME` in both URIs. `amqp://` alone is always the default virtual host (from the source, not tested).

**3. Check the four places, in the order in which a message moves.**

```
-- both counts must be 0
select count("OutboxId") as with_outbox_id,
       count("InboxMessageId") as with_inbox_message_id,
       min("SentTime") as oldest
from "OutboxMessage";
```

```
# delayed messages: look at messages_delayed (%2F is the default virtual host)
curl -s -u USER:PASSWORD \
  'http://BROKER:15672/api/exchanges/%2F?columns=name,type,messages_delayed'

# orders and orders_error
rabbitmqctl list_queues name messages_ready messages_unacknowledged
```

Go on when all of them are 0, three times in a row, a few seconds apart. **Do not look only at the queue:** in the test it was empty while one message still waited in the delayed exchange. In a RabbitMQ cluster, ask every node: the plugin counts only the messages on its own node (from its source, not tested).

Some numbers may not reach 0:

- **The queue,** because another team keeps publishing, **or the delayed messages,** because one is scheduled for next week. Wolverine handled both kinds once in the test, so you can switch.
- **`orders_error`,** because a message fails again. If `OutboxMessage` is empty, you can switch and move it back later. In the test, Wolverine then handled it once.
- **`OutboxMessage`.** Do not switch yet. Rows with an `OutboxId` wait for the outbox delivery, so check that it runs. Rows with an `InboxMessageId` belong to a message that a consumer has not finished: repeat step 2. If such a row stays while the queue, the delayed messages and `orders_error` are empty, its message is gone and v8 will not send it. Treat it as in [Rows are left](https://hunggithubuser.github.io/reliable-backend/blog/migrate-masstransit-v8-to-wolverine-dotnet.html#wrong), then go on.

**4. Stop every v8 instance that consumes from this queue, count `OutboxMessage` once more, then start Wolverine.** v8 can leave rows behind when it is killed, or when its shutdown timeout ends before a slow handler does, also when your last count was 0. In the second case it still exits with code 0. If the count is not 0, do not start Wolverine yet: start v8 again **with its consumers** and its outbox delivery, and go back to step 3. In the test it sent them all within 8 seconds, 2 of 900 events twice with the same `MessageId`. If rows are left after every stop, [give v8 more time to stop](https://hunggithubuser.github.io/reliable-backend/blog/migrate-masstransit-v8-to-wolverine-dotnet.html#shutdown-time) first.

A normal rolling update in Kubernetes lets both consume at once. In the test, failed messages then ended in two places, and when v8 was killed, Wolverine could handle an order that v8 had already handled. So scale v8 to 0 and wait until its pods are gone before you deploy.

**5. Send one message and follow it.** Check its result in your own tables, and check that `wolverine_dead_letters` is empty. Then start the publishers. Leave the exchanges that MassTransit made: services on v8 still publish through them.

## If something goes wrong

| What you see | What to do |
|---|---|
| Wolverine does not start, `PRECONDITION_FAILED` in the log | Nothing is lost: the messages stay in the queue. Add the `InteropFriendly` setting from [step 2](https://hunggithubuser.github.io/reliable-backend/blog/migrate-masstransit-v8-to-wolverine-dotnet.html#before). Do not use `DisableDeadLetterQueueing()` instead: without message storage, Wolverine then lost the message that failed |
| Wolverine does not start, `MissingPreBuiltTypesException` in the log | Nothing is lost: the messages stay in the queue. [Generate the handler code](https://hunggithubuser.github.io/reliable-backend/blog/migrate-masstransit-v8-to-wolverine-dotnet.html#generated-code) in the build and deploy again |
| The handler runs with empty fields | Stop Wolverine at once: messages it has handled are gone from the queue. Add `UseMassTransitInterop()`. If you have it, look for a second message type in the queue ([step 2](https://hunggithubuser.github.io/reliable-backend/blog/migrate-masstransit-v8-to-wolverine-dotnet.html#before)) |
| Rows are left in `OutboxMessage`, and Wolverine has already started (if not, follow [step 4](https://hunggithubuser.github.io/reliable-backend/blog/migrate-masstransit-v8-to-wolverine-dotnet.html#day)) | See which kind they are with the query in [step 3](https://hunggithubuser.github.io/reliable-backend/blog/migrate-masstransit-v8-to-wolverine-dotnet.html#day). **Rows with an `OutboxId`:** start v8 once more with the outbox delivery, but without its `AddConsumer` and `ReceiveEndpoint` lines. In the test it sent them, and Wolverine handled each once. **Rows with an `InboxMessageId`:** v8 does not send them any more once Wolverine has taken the message. Some were already sent, some not. Read them with `select "MessageId", "MessageType", "Body" from "OutboxMessage" where "InboxMessageId" is not null;` and look for the order number from `Body` at the receiver, not only for the `MessageId`: your Wolverine handler may have sent the same event under another one. Publish what is missing with the old `MessageId`, then delete the row |
| An order was handled twice | Wolverine does not read v8's `InboxState`, so a late copy of an old message runs again. Only a check on your own key stops it |
| Rows in `wolverine_dead_letters` | Fix the cause, then [mark them as replayable](https://wolverinefx.net/guide/durability/dead-letter-storage.html) (from the documentation, not tested) |

**Going back to v8.** Keep the v8 release ready to deploy and leave its tables alone. Stop the publishers and wait until Wolverine has nothing left in its own inbox:

```
select count(*) from wolverine.wolverine_incoming_envelopes
where status <> 'Handled';
```

At 0, stop Wolverine and count once more. If it is not 0 now, start Wolverine again and repeat. Then start v8. In the test, v8 handled the new messages and sent its old outbox rows with an `OutboxId`; for the other kind, see the table. Two things did not come back: Wolverine's dead letters stayed in its table, and a late copy of a message that Wolverine had handled ran again. If your new service also sends messages, check `wolverine_outgoing_envelopes` as well; the test service sent none.

## A week later

When no service that uses this database is on v8 any more, and `OutboxMessage` is still empty, make a backup. Then:

```
drop table "OutboxMessage", "OutboxState", "InboxState";
```

After this there is no way back to v8. If EF Core migrations manage these tables, remove them from the model and let a migration do it. In the test, Wolverine went on handling messages after the drop.

## What was tested, and what was not

Ten test cases gave the same result in 3 of 3 runs on GitHub's machines. One was a control: v8 stopped and started again.

- **Small numbers:** 10 to 14 messages per scenario, and one message type. Not a load test.
- **Not tested:** MassTransit v9, sagas, request/response, messages scheduled with Quartz.NET or Hangfire, messages from Wolverine to v8, quorum queues, a RabbitMQ cluster, other brokers, SQL Server, and a crash of Wolverine, RabbitMQ or PostgreSQL in the middle of the switch.
- **Stopping and killing v8, slow handlers, and both consuming at once:** [separate tests](https://github.com/HungGithubUser/reliable-orders/tree/96c52015ee1d0452d2430c20d95072688565d74c/lab) with two processes, 3 runs each, up to about 4,400 orders per run.
- **One process in the ten test cases:** the old and the new service ran one after the other in the same test process, so they shared one version of RabbitMQ.Client.
- **Checked outside those tests:** the start without generated code, the database right, and RabbitMQ 4.3.9. A test project cannot show the first one, because Wolverine keeps compiling at startup when a test framework is loaded. I used small published programs, 3 runs for each setting. They are not on GitHub.

Still deciding? The [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html#v8) has the short version, and what to check if you stay on v8.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
