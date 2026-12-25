# What a free first look reply looks like: an example

Markdown version of https://hunggithubuser.github.io/reliable-backend/sample-first-look.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/sample-first-look.html
- Summary: An example of the short written reply you get from a free first look: the failure cases in one .NET Kafka consumer, each linked to a published, tested post.

[← Free first look](https://hunggithubuser.github.io/reliable-backend/review.html#free)

This is the kind of reply a free first look gets. This one covers one consumer in my own sample service: [OrderEventsConsumer.cs](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Messaging/OrderEventsConsumer.cs) in reliable-orders, as it was before the fixes described in the [sample report](https://hunggithubuser.github.io/reliable-backend/sample-review.html). It is not a client reply; I have no client replies to show yet.

A real reply is up to this long, comes by e-mail within 3 working days, and covers only the code you sent.

**Subject:** Re: Free first look

Hi,

Thanks for sending OrderEventsConsumer.cs. It reads order events from Kafka and updates the read model in PostgreSQL. Here is what I see.

**Already right**

- Offsets are committed after the read model is updated, so a crash replays a message instead of losing it. ([Why that matters, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html).)
- The projector reports duplicates and your comments call it idempotent, so a replay should not apply an event twice. That holds if it saves the message id in the same transaction as its update; that code is not in this file, so please check it. ([Idempotent consumers, tested](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).)

**What I would look at first**

1. **A short database outage stops the service.** Every exception gets the same four quick retries and then a dead letter, and writing the dead letter needs the database too. A routine failover is treated like a bad message. In the full review I reproduced this with a 15-second outage. ([Which Npgsql errors are transient, tested](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html); [retries and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).)
2. **Dead letters cannot be replayed.** They are stored without their key, topic, partition or offset, and nothing in this file puts them back. Without a replay path elsewhere, every one is a manual fix in production. ([Dead letters and replay](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#dead-letters).)
3. **The processed-message table may grow forever.** Nothing in this file deletes old ids, so check that something does. Without a cleanup it mostly costs disk space: in my test, the insert was about as cheap at a million rows as at a thousand. ([Retention, in the idempotent consumers post](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).)
4. **One synchronous commit per message caps throughput.** Committing every offset synchronously is safe but slow; storing offsets after the work and committing on an interval keeps the safety, as long as `AutoOffsetReset.Earliest` stays set, as it is here. ([Measured in the offsets post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html).)

If you want to go further, the [one-handler review](https://hunggithubuser.github.io/reliable-backend/review.html#pricing) backs the first point with a failing test where your setup allows it, otherwise a step-by-step scenario, and describes the smallest fix. If not, I hope the list is useful on its own.

Duong Quang Hung

## Want one for your code?

Send one consumer, handler or outbox relay. Only send code you are allowed to share, or a trimmed copy without names and secrets. Free, up to 4 a month.

[Ask for a free first look](mailto:hungduong150698@gmail.com?subject=Free%20first%20look&body=Hi%20Hung%2C%0A%0AWe%20use%20%28Kafka%20%2F%20RabbitMQ%20%2F%20Service%20Bus%20%2F%20other%29%20with%20%28MassTransit%20%2F%20Wolverine%20%2F%20Confluent.Kafka%20%2F%20other%29.%0AThe%20code%20to%20look%20at%20is%20attached%20or%20linked%20%28only%20code%20we%20may%20share%29.%0AMay%20AI%20tools%20be%20used%20on%20this%20code%3F%20%28yes%20%2F%20no%29%3A%20%0AWhat%20worries%20us%3A%20%0A)
