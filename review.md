# Duplicate invoices, lost messages, events out of order: find out why your .NET system does it

Markdown version of https://hunggithubuser.github.io/reliable-backend/review.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/review.html
- Summary: A one-week, fixed-price review of how one .NET service publishes and consumes messages: lost, duplicated and out-of-order messages, outages, retries and dead letters. Written report with reproduced findings. No useful findings, no fee.

A fixed-price review of one service that uses Kafka, RabbitMQ, Azure Service Bus or SQS. One week, €450. Serious findings come with a failing test or a step-by-step scenario. No useful findings, no fee.

[Ask for a review](mailto:hungduong150698@gmail.com?subject=Reliability%20review&body=Hi%20Hung%2C%0A%0AWe%20run%20.NET%20with%20%28Kafka%20%2F%20RabbitMQ%20%2F%20Service%20Bus%20%2F%20SQS%29%20and%20would%20like%20a%20review%20of%20one%20service.%0A%0AWhat%20worries%20us%3A%20%0AWhen%20we%20could%20start%3A%20%0A) [Book a 30-min call](https://calendar.google.com/calendar/appointments/schedules/AcZssZ3cji4v46nj5j80hspZmGvLMP129gercpRCP8eV1KLiZqMRVv5ztXBoXTqFyh6J41Hl6kdbFwEH)

Or write to hungduong150698@gmail.com. I reply to every email within one working day.

Did it already happen? Tell me what you saw and when. If you suspect one handler, that is the €180 size. If you do not know where it goes wrong, start with €450. Do you want one known bug fixed, not a report? That is a separate offer on Upwork: [one bug fixed, with a test that fails before the fix, from $60](https://www.upwork.com/services/product/2135322254013032113). Not ready to buy? [Get a free first look](https://hunggithubuser.github.io/reliable-backend/review.html#free) at one consumer or handler.

## See one: Microsoft's eShop

eShop is Microsoft's reference app for .NET microservices. It is a demo, and its authors flag the first of these gaps themselves, but the same code copied into a real system behaves like this:

| What the review found | What it would cost in production |
|---|---|
| A handler fails and the message is acknowledged anyway | The order stays in "stock confirmed" and stock is never reduced. One log warning is the only trace. |
| The outbox stores an event, but nothing re-sends it after a failed publish | The order waits until someone notices and fixes it by hand. |
| Events are marked published without a broker confirm | A broker restart can lose the event while the outbox says it was sent. |
| A redelivered "order paid" message runs twice | Stock is reduced twice: 10 units minus an order of 2 leaves 6, not 8. |

Ten tests come with the report; seven fail, and they prove the four findings. You can run them without Docker. [Report and tests on GitHub](https://github.com/HungGithubUser/eshop-reliability-review) · [The findings explained](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html) · [Another full sample report](https://hunggithubuser.github.io/reliable-backend/sample-review.html)

## Pick a size

### One handler · €180

Three days. Is it safe to run twice, what happens when it fails, and where do its messages go?

### One service · €450

One week. Publishing, consuming, ordering, retries, concurrency and operations. Includes a 30-minute walkthrough call. Start here if unsure.

### One flow across services · €950

Two weeks. Every publisher, the outbox, the broker setup and every consumer on the way. Includes a kickoff and a walkthrough call.

**No useful findings, no fee.** If the report contains nothing you think is worth acting on, tell me why and you do not pay. This applies to all three sizes. You are invoiced after delivery. Ask me for the first possible start date.

Want the fixes done too? €40/hour, scoped from the report.

Does someone else decide? Copy this:

> I would like an outside check of how one of our services handles messages. It takes one week and costs €450 (or three days and €180 for a single handler), invoiced after we have the report. If nothing in the report is worth acting on, we do not pay. The reviewer is Duong Quang Hung, a .NET backend engineer: https://hunggithubuser.github.io/reliable-backend/review.html. We get a written report: each finding with its severity, the code involved and the smallest fix. Serious findings come with a failing test or a step-by-step scenario, and the fix list is estimated in days. From us it needs a 30-minute call to start and read-only access to the code and configuration. It needs no production data. The reviewer will sign an NDA. Section 1 of this sample report is written for whoever decides: https://hunggithubuser.github.io/reliable-backend/sample-review.html

[Ask for a review](mailto:hungduong150698@gmail.com?subject=Reliability%20review&body=Hi%20Hung%2C%0A%0AWe%20run%20.NET%20with%20%28Kafka%20%2F%20RabbitMQ%20%2F%20Service%20Bus%20%2F%20SQS%29%20and%20would%20like%20a%20review%20of%20one%20service.%0A%0AWhat%20worries%20us%3A%20%0AWhen%20we%20could%20start%3A%20%0A) [Book a 30-min call](https://calendar.google.com/calendar/appointments/schedules/AcZssZ3cji4v46nj5j80hspZmGvLMP129gercpRCP8eV1KLiZqMRVv5ztXBoXTqFyh6J41Hl6kdbFwEH)

## What you get

- **A written report:** a one-table summary for whoever decides, then each finding with its severity, the scenario that triggers it, the code involved and the smallest fix.
- **Reproductions** of the serious findings: a failing test where your setup allows it, otherwise a step-by-step scenario.
- **A prioritised fix list**, estimated in days, that your team can pick up directly.

To start, I need a 30-minute call and read-only access to the code and the broker and database configuration, with passwords and keys removed. I work during your afternoon in Central Europe (about 12:00–17:00 CET). The method is public: [how I review a message-processing system](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html).

Comparing offers or checking a fix? [Five things to check before you pay for a review](https://hunggithubuser.github.io/reliable-backend/blog/what-a-backend-review-should-find.html) · [How to tell that a bug is really fixed](https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html)

![Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/hung.jpg)

**You work with me directly.** Duong Quang Hung, .NET backend engineer in Ho Chi Minh City, formerly a backend lead at Thoughtworks. No account managers, no subcontracting: the person on the intro call is the person reading your code. [More about me](https://hunggithubuser.github.io/reliable-backend/en.html).

## Free first look

**Send me one consumer, handler or outbox relay.** Within 3 working days you get a short written reply with the failure cases I see in it.

Up to 4 a month, first come first served. No call, no contract. Send only code you are allowed to share, without names and secrets. [See an example reply](https://hunggithubuser.github.io/reliable-backend/sample-first-look.html).

[Ask for a free first look](mailto:hungduong150698@gmail.com?subject=Free%20first%20look&body=Hi%20Hung%2C%0A%0AWe%20use%20%28Kafka%20%2F%20RabbitMQ%20%2F%20Service%20Bus%20%2F%20other%29%20with%20%28MassTransit%20%2F%20Wolverine%20%2F%20Confluent.Kafka%20%2F%20other%29.%0AThe%20code%20to%20look%20at%20is%20attached%20or%20linked%20%28only%20code%20we%20may%20share%29.%0AMay%20AI%20tools%20be%20used%20on%20this%20code%3F%20%28yes%20%2F%20no%29%3A%20%0AWhat%20worries%20us%3A%20%0A)

hungduong150698@gmail.com

Want to check a handler yourself first? The [crash map](https://hunggithubuser.github.io/reliable-backend/blog/crash-map.html) shows what your customer gets if it stops after each step.

## Questions

**Do you need access to production?**

No. Read-only access to the code and the configuration is enough. I never need production data or credentials.

**Will you sign an NDA?**

Yes. I work on your systems or from a copy you give me, and delete my copy after the review.

**Do you use AI tools?**

Only if you say yes first. With AI tools, parts of your code are sent to the tool's provider, so I ask before we start. If you say no, or say nothing, I work without them. Either way I check every finding myself.

**What is not included?**

Security, load testing and infrastructure as code.

**Which stacks do you cover?**

.NET (Core and Framework) with Kafka, RabbitMQ, Azure Service Bus or SQS/SNS; PostgreSQL or SQL Server; plain clients, MassTransit, NServiceBus, Wolverine or a home-grown layer. No message broker? For duplicates and lost updates from retries, background jobs or concurrent requests in a .NET app on PostgreSQL, see [PostgreSQL help for .NET teams](https://hunggithubuser.github.io/reliable-backend/postgresql.html).

**Can I speak to a reference?**

Not for a review yet: this is a new service and I have no review clients to name. What you can check today: the [eShop report and its tests](https://github.com/HungGithubUser/eshop-reliability-review), which you can run yourself, and the [sample report](https://hunggithubuser.github.io/reliable-backend/sample-review.html). You are invoiced after delivery, and you do not pay if nothing in the report is worth acting on.

**Is the sample report a real client?**

No. It is a review of my own open-source service, [reliable-orders](https://github.com/HungGithubUser/reliable-orders), done exactly as I would for you, and the fixes for its top three findings are public too: [how they were fixed](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html). A second sample reviews the messaging code of Microsoft's [eShop](https://github.com/HungGithubUser/eshop-reliability-review); its findings and tests were shared with the eShop team in [dotnet/eShop#1134](https://github.com/dotnet/eShop/issues/1134).

**Prefer to do it yourselves?**

Use the free [40-point checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html). It is the same ground, without the reproductions.

[Ask for a review](mailto:hungduong150698@gmail.com?subject=Reliability%20review&body=Hi%20Hung%2C%0A%0AWe%20run%20.NET%20with%20%28Kafka%20%2F%20RabbitMQ%20%2F%20Service%20Bus%20%2F%20SQS%29%20and%20would%20like%20a%20review%20of%20one%20service.%0A%0AWhat%20worries%20us%3A%20%0AWhen%20we%20could%20start%3A%20%0A) [Book a 30-min call](https://calendar.google.com/calendar/appointments/schedules/AcZssZ3cji4v46nj5j80hspZmGvLMP129gercpRCP8eV1KLiZqMRVv5ztXBoXTqFyh6J41Hl6kdbFwEH)
