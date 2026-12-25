# I find and fix backend bugs, and prove it with a test.

Markdown version of https://hunggithubuser.github.io/reliable-backend/en.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/en.html
- Summary: I find and fix backend bugs in .NET systems and prove each fix with a test: lost or duplicate messages, race conditions, jobs that run twice. Fixed-price review, €450.

![Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/hung.jpg)

Customers charged twice, orders that disappear, errors nobody can reproduce. I'm Duong Quang Hung, a .NET backend engineer (ex-Thoughtworks backend lead). I reproduce the bug in a failing test, fix it, and you keep the test. I am available 15–20 hours a week, 12:00–17:00 CET.

[Describe your problem](mailto:hungduong150698@gmail.com?subject=.NET%20backend%20help&body=Hi%20Hung%2C%0A%0AWhat%20goes%20wrong%3A%20%0AWhat%20we%20expected%20instead%3A%20%0AWhat%20the%20app%20is%20built%20with%2C%20if%20you%20know%3A%20%0A) [Book a 30-min call](https://calendar.google.com/calendar/appointments/schedules/AcZssZ3cji4v46nj5j80hspZmGvLMP129gercpRCP8eV1KLiZqMRVv5ztXBoXTqFyh6J41Hl6kdbFwEH)

Or write to hungduong150698@gmail.com. I reply to every email within one working day. A one-week review is €450 fixed: no useful findings, no fee. One bug fixed costs from $60 (on Upwork).

You do not need to know the cause. I fix bugs in .NET (C#), Ruby on Rails and Node.js/TypeScript apps, and in PostgreSQL databases. If you do not know what yours is built with, ask. Are you a developer? [Send me one consumer, handler or outbox relay for a free first look](https://hunggithubuser.github.io/reliable-backend/review.html#free): a short written reply within 3 working days, no call, up to 4 a month.

**Check my work before you write.** I reviewed the messaging code of Microsoft's demo shop, eShop, and found four problems. The [report and ten tests](https://github.com/HungGithubUser/eshop-reliability-review) are public. There is also an [open pull request by someone else](https://github.com/dotnet/eShop/pull/1138) that proposes a fix for each of them. On 25 December 2026 it was not merged, and the eShop team had not replied.

## What I can do for you

**Message-processing reliability review**Your system loses, duplicates or reorders messages and nobody knows where. In one week I trace how one .NET service publishes and consumes them, and you get a written report with the fixes in order of priority.

€450 fixed · no useful findings, no fee · [How it works](https://hunggithubuser.github.io/reliable-backend/review.html) · [See a sample report](https://hunggithubuser.github.io/reliable-backend/sample-review.html)

**One bug fixed**Tell me what goes wrong and, if you know, how to trigger it. I write a test that fails because of it, fix the code, and send you both with a short note: the cause, the result of your other tests if they can be run, and what I did not check. If I cannot reproduce it, I tell you what I tried, cancel the order, and you pay nothing.

$60 if you can trigger it every time (3 days) · $150 if it only happens sometimes (5 days) · $300 across two services (7 days) · [How it works and an example](https://hunggithubuser.github.io/reliable-backend/bugfix.html)

**PostgreSQL help for .NET teams**Updates that vanish, rows written twice, connection pool errors: I find the cause in your code and SQL and give you the smallest fix.

one bug from $60, reviews €180 or €450 · [How it works](https://hunggithubuser.github.io/reliable-backend/postgresql.html)

**Part-time backend capacity**An extra .NET developer for 15–20 hours a week, without hiring. Ask me for the first possible start date. I work 12:00–17:00 CET, you deal with me directly, and I do not subcontract.

€40/hour · monthly · [Ask if I am available](mailto:hungduong150698@gmail.com?subject=Part-time%20.NET%20developer&body=Hi%20Hung%2C%0A%0AThe%20project%20and%20stack%3A%20%0AHours%20per%20week%3A%20%0AStart%20date%3A%20%0A)

**Fix sprint**I implement the fixes from the report: outbox, idempotent consumers, retries and dead-letter handling, with tests against real infrastructure.

€40/hour

## Selected work

- **Refund fraud detection** (Thoughtworks, Australian energy retailer): backend lead; .NET microservices consume CRM events through Kafka and score them in a recoverable pipeline. Automated about 2 FTE of manual review.
- **Car booking & cancellation** (Ascenda, travel/loyalty platform): traceable event-driven transaction model in Ruby on Rails, Kafka and PostgreSQL; reduced the flight payment error rate.
- **From a monolith towards microservices** (Ansarada, Australian SaaS).
- **Open source:** [reliable-orders](https://github.com/HungGithubUser/reliable-orders): outbox with a LISTEN/NOTIFY relay, idempotent and per-key parallel Kafka consumers, dead-letter parking and replay, Testcontainers tests.
- **Constructed example, not client work:** [rails-payment-webhook-bugfix](https://github.com/HungGithubUser/rails-payment-webhook-bugfix): a Rails payment webhook that credits an order twice, with the failing test and the fix.

C# · .NET · ASP.NET Core · Kafka · AWS · PostgreSQL · Marten · Docker · Kubernetes · Testcontainers

## What happens after you write

1. [Email me](mailto:hungduong150698@gmail.com?subject=.NET%20backend%20help) what goes wrong and what you expected instead. You do not need to know the cause or the technical words for it.
2. To look at your code I need read-only access, with passwords and keys removed. I never need production data or credentials, and I will sign an NDA. Has your developer left? Tell me where the code is kept (for example GitHub), and I will explain how to give me that access.
3. You pay for a review after delivery: I invoice it once you have the report.

## Writing

**If you hire developers**

- [Customers are charged or emailed twice: how to find out why](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html)
- [It works in testing and breaks when everyone joins at once](https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html)
- [Is the bug really fixed? Ask for the test that failed before](https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html)
- [Paying for a backend review? Check these five things first](https://hunggithubuser.github.io/reliable-backend/blog/what-a-backend-review-should-find.html)
- [Is AI-written code ready for production? 30 versions of one payment service, tested](https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html)

**If you write the code**

- [The outbox relay that silently skips messages: sequence ids and commit order in PostgreSQL](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html)
- [Per-key parallel Kafka consumers in .NET: over 20x throughput without breaking order or losing offsets](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html)
- [Four ways a .NET RabbitMQ app loses or duplicates messages, shown on Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html)
- [The outbox pattern in .NET without a framework (and the 3 bugs it prevents)](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html)
- [Free PDF: The .NET Message Processing Reliability Checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html) (40 checks)

[All articles](https://hunggithubuser.github.io/reliable-backend/blog/), grouped by problem
