# Duplicate invoices, lost messages, events out of order: find out why your .NET system does it

Markdown version of https://hunggithubuser.github.io/reliable-backend/review.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/review.html
- Summary: A one-week, fixed-price review of how one .NET service publishes and consumes messages: lost, duplicated and out-of-order messages, outages, retries and dead letters. Written report; serious findings come with a failing test or a step-by-step scenario. No useful findings, no fee.

I review one service that uses Kafka, RabbitMQ, Azure Service Bus or SQS. One week, €450 fixed, a written report. No useful findings, no fee.

[Ask for a review](mailto:hungduong150698@gmail.com?subject=Reliability%20review&body=Hi%20Hung%2C%0A%0AWe%20run%20.NET%20with%20%28Kafka%20%2F%20RabbitMQ%20%2F%20Service%20Bus%20%2F%20SQS%29%20and%20would%20like%20a%20review%20of%20one%20service.%0A%0AWhat%20worries%20us%3A%20%0AWhen%20we%20could%20start%3A%20%0A) [Book a 30-min call](https://calendar.google.com/calendar/appointments/schedules/AcZssZ3cji4v46nj5j80hspZmGvLMP129gercpRCP8eV1KLiZqMRVv5ztXBoXTqFyh6J41Hl6kdbFwEH)

Or write to hungduong150698@gmail.com. I reply to every email within one working day. You do not need to know the cause. For the one-week review I need a 30-minute call to start and read-only access to the code and configuration. No production data. At an international software consultancy I designed and built a system that reads refund requests from Kafka and checks them for fraud.

![Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/hung.jpg)

**You work with me directly.** Duong Quang Hung, .NET backend engineer in Ho Chi Minh City, formerly a backend lead at an international software consultancy. The person on the first call is the person who reads your code. [More about me](https://hunggithubuser.github.io/reliable-backend/en.html)

**Check my work before you write.** A public example: my review of the messaging code of Microsoft's demo shop, eShop, found four problems. The [report and ten tests](https://github.com/HungGithubUser/eshop-reliability-review) are public. It is my own project, made with AI tools; Microsoft did not order it. There is also an [open pull request by someone else](https://github.com/dotnet/eShop/pull/1138) that proposes a fix for each of them. On 25 December 2026 it was not merged, and the eShop team had not replied.

## What a review finds

These are the four problems in eShop. It is a demo, and its authors flag the first one themselves, but the same code copied into a real system behaves like this:

| What the review found | What it would cost in production |
|---|---|
| A handler fails and the message is acknowledged anyway | The order stays in "stock confirmed" and stock is never reduced. One log warning is the only trace. |
| The outbox stores an event, but nothing re-sends it after a failed publish | The order waits until someone notices and fixes it by hand. |
| Events are marked published without a broker confirm | A broker restart can lose the event while the outbox says it was sent. |
| A redelivered "order paid" message runs twice | Stock is reduced twice: 10 units minus an order of 2 leaves 6, not 8. |

## What one finding looks like

Every finding in your report has the same parts. This is the fourth one from the eShop report, shortened:

### A redelivered "order paid" message reduces stock twice Medium

**What**

The handler takes the items out of stock and saves, but does not record that it handled this message. If the service stops after the save and before it confirms the message, RabbitMQ delivers it again.

**Impact**

Products show as sold out while they are still on the shelf.

**Evidence**

A failing test: 10 in stock, an order of 2, the same message handled twice. Expected 8 left, found 6.

**Fix**

Save the message id in the same transaction as the stock change, and skip an id that is already there.

**Effort**

2 to 4 hours

[Read a full sample report](https://hunggithubuser.github.io/reliable-backend/sample-review.html) · [All four eShop findings explained](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html)

## Pick a size

### One handler · €180

Three days. Is it safe to run twice, what happens when it fails, and where do its messages go?

### One service · €450

One week; two weeks if you do not want AI tools used on your code. Publishing, consuming, ordering, retries, concurrency and operations. An API and its worker count as one service, up to about 40 places in the code that write to the database. If yours is bigger, we agree on the part I review before you order. Includes a 30-minute walkthrough call. Start here if unsure.

### One flow across services · €950

Two weeks. Every publisher, the outbox, the broker setup and every consumer on the way. Includes a kickoff and a walkthrough call.

Did it already happen? Tell me what you saw and when. If you suspect one handler, that is the €180 size. If you do not know where it goes wrong, start with €450.

**No useful findings, no fee.** If the report contains nothing you think is worth acting on, tell me why and you do not pay. This applies to all three sizes. You are invoiced after delivery. Ask me for the first possible start date. The time counts from the start date we agree, once I can open your code.

Want the fixes done too? €40/hour, scoped from the report.

[Ask for a review](mailto:hungduong150698@gmail.com?subject=Reliability%20review&body=Hi%20Hung%2C%0A%0AWe%20run%20.NET%20with%20%28Kafka%20%2F%20RabbitMQ%20%2F%20Service%20Bus%20%2F%20SQS%29%20and%20would%20like%20a%20review%20of%20one%20service.%0A%0AWhat%20worries%20us%3A%20%0AWhen%20we%20could%20start%3A%20%0A) [Book a 30-min call](https://calendar.google.com/calendar/appointments/schedules/AcZssZ3cji4v46nj5j80hspZmGvLMP129gercpRCP8eV1KLiZqMRVv5ztXBoXTqFyh6J41Hl6kdbFwEH)

**Does someone else decide? Copy this text for them**

> I would like an outside check of how one of our services handles messages. It takes one week (two weeks without AI tools) and costs €450 (or three days and €180 for a single handler), invoiced after we have the report. If nothing in the report is worth acting on, we do not pay. The reviewer is Duong Quang Hung, a .NET backend engineer: https://hunggithubuser.github.io/reliable-backend/review.html. We get a written report: each finding with its severity, the code involved and the smallest fix. Serious findings come with a failing test or a step-by-step scenario, and the fix list is estimated in hours. From us it needs a 30-minute call to start and read-only access to the code and configuration. It needs no production data. The reviewer works from Vietnam, will sign an NDA, and uses AI tools on our code only if we say yes first. Section 1 of this sample report is written for whoever decides: https://hunggithubuser.github.io/reliable-backend/sample-review.html

## How the week goes

1. **A 30-minute call.** You tell me what worries you. I get read-only access to the code and the broker and database configuration, with passwords and keys removed. No production data.
2. **I map the flows and follow one message** through your service: what happens if any part on its way is slow, down, restarted or doubled?
3. **I search the code** for the patterns that lose, repeat or reorder messages.
4. **I try to break the riskiest part.** Serious findings get a failing test where your setup allows it, otherwise a step-by-step scenario.
5. **You get the report:** a one-table summary for whoever decides, each finding with its severity and smallest fix, and a fix list in order, estimated in hours.
6. **A 30-minute walkthrough call.** You are invoiced after delivery.

This is the €450 size. I work during your afternoon in Central Europe (about 12:00–17:00 CET). The method is public: [how I review a message-processing system](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html).

## Still on MassTransit v8?

**Nothing stops working on 1 January.** [Support for v8 ends on 31 December 2026](https://massient.com/), but it stays available. The [free guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html#v8) compares staying, paying for v9 and leaving, and the [checklist](https://hunggithubuser.github.io/reliable-backend/blog/migrate-masstransit-v8-to-wolverine-dotnet.html) has the steps for a move to Wolverine.

Want your own code checked before you decide? It is the same review, at the same prices. Write "MassTransit v8" [in your email](mailto:hungduong150698@gmail.com?subject=MassTransit%20v8%20review), and I start with the outbox, the queues and `_error`.

**I have not used RabbitMQ or MassTransit in a paid job, and I have not run v9.** What I know about them comes from [tests you can run](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/MassTransitSwitch.Tests) and public code reviews. My paid work was with Kafka, Wolverine and Amazon SQS.

## When this is not the right offer

- **You know the bug and want it gone.** Then you need a fix, not a report: [one bug fixed, with a test that fails before the fix, from $60](https://hunggithubuser.github.io/reliable-backend/bugfix.html).
- **You have no message broker.** For lost updates and double rows in a .NET app on PostgreSQL, see [PostgreSQL help for .NET and Rails teams](https://hunggithubuser.github.io/reliable-backend/postgresql.html).
- **You need a security review, load testing or infrastructure work.** I do not do those.
- **It is a healthcare system.** I do not take those.
- **You want to do it yourselves.** Use the free [40-point checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html) or the [crash map](https://hunggithubuser.github.io/reliable-backend/blog/crash-map.html).

## Free first look

**Send me one consumer, handler or outbox relay.** Within 3 working days you get a short written reply with the failure cases I see in it.

Up to 4 a month, first come first served. No call, no contract. Send only code you are allowed to share, without names and secrets. [See an example reply](https://hunggithubuser.github.io/reliable-backend/sample-first-look.html).

[Ask for a free first look](mailto:hungduong150698@gmail.com?subject=Free%20first%20look&body=Hi%20Hung%2C%0A%0AWe%20use%20%28Kafka%20%2F%20RabbitMQ%20%2F%20Service%20Bus%20%2F%20other%29%20with%20%28MassTransit%20%2F%20Wolverine%20%2F%20Confluent.Kafka%20%2F%20other%29.%0AThe%20code%20to%20look%20at%20is%20attached%20or%20linked%20%28only%20code%20we%20may%20share%29.%0AMay%20AI%20tools%20be%20used%20on%20this%20code%3F%20%28yes%20%2F%20no%29%3A%20%0AWhat%20worries%20us%3A%20%0A)

hungduong150698@gmail.com

## Questions

**Do you need access to production?**

No. Read-only access to the code and the configuration is enough, or a ZIP file of both. I never need production data or credentials.

**Will you sign an NDA?**

Yes. I work alone, from Vietnam, and do not subcontract. I work on your systems or from a copy you give me, and delete my copy after the review.

**Do you use AI tools?**

Only if you say yes first. With AI tools, parts of your code are sent to the tool's provider, which may keep them under its own terms. I cannot delete those. So I ask before we start. If you say no, or say nothing, I work without them, and the €450 review takes two weeks instead of one. Either way I check every finding myself.

**Which stacks do you cover?**

.NET (Core and Framework) with Kafka, RabbitMQ, Azure Service Bus or SQS/SNS; PostgreSQL or SQL Server; plain clients, MassTransit, NServiceBus, Wolverine or a home-grown layer. My paid work was with Kafka, Wolverine and Amazon SQS. RabbitMQ, MassTransit and Azure Service Bus I know from my own tests and articles. I have not used NServiceBus in a paid job.

**Can I speak to a reference?**

Not for a review yet: this is a new service and I have no review clients to name. What you can check today: the [eShop report and its tests](https://github.com/HungGithubUser/eshop-reliability-review), which you can run yourself, and the [sample report](https://hunggithubuser.github.io/reliable-backend/sample-review.html). You are invoiced after delivery, and you do not pay if nothing in the report is worth acting on.

**Is the sample report a real client?**

No. It is a review of my own open-source service, [reliable-orders](https://github.com/HungGithubUser/reliable-orders), done the way I would do yours. The tests for six of its seven findings came afterwards. All seven are now fixed in public: [how the first three were fixed](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html). The report also says what it missed. A second sample reviews the messaging code of Microsoft's [eShop](https://github.com/HungGithubUser/eshop-reliability-review); its findings and tests were shared with the eShop team in [dotnet/eShop#1134](https://github.com/dotnet/eShop/issues/1134).

Comparing offers? [Five things to check before you pay for a review](https://hunggithubuser.github.io/reliable-backend/blog/what-a-backend-review-should-find.html) · [How to tell that a bug is really fixed](https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html)

[Ask for a review](mailto:hungduong150698@gmail.com?subject=Reliability%20review&body=Hi%20Hung%2C%0A%0AWe%20run%20.NET%20with%20%28Kafka%20%2F%20RabbitMQ%20%2F%20Service%20Bus%20%2F%20SQS%29%20and%20would%20like%20a%20review%20of%20one%20service.%0A%0AWhat%20worries%20us%3A%20%0AWhen%20we%20could%20start%3A%20%0A) [Book a 30-min call](https://calendar.google.com/calendar/appointments/schedules/AcZssZ3cji4v46nj5j80hspZmGvLMP129gercpRCP8eV1KLiZqMRVv5ztXBoXTqFyh6J41Hl6kdbFwEH)
