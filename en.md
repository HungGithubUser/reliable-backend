# Part-time .NET backend engineer for European teams

Markdown version of https://hunggithubuser.github.io/reliable-backend/en.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/en.html
- Summary: Duong Quang Hung, .NET backend engineer, formerly a backend lead at Thoughtworks. 15–20 hours a week, 12:00–17:00 CET, €40/hour. One bug fixed from $60, a one-week review €450.

![Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/hung.jpg)

I'm Duong Quang Hung, formerly a backend lead at Thoughtworks. Customers charged twice, orders that disappear, errors nobody can reproduce: I find and fix backend bugs, and prove it with a test.

- **Available:** 15–20 hours a week, 12:00–17:00 CET
- **Price:** €40/hour. Or fixed: one bug in a .NET, Rails or Node.js app from $60 (on Upwork), a one-week review €450, of a .NET service or of [one AI integration](https://hunggithubuser.github.io/reliable-backend/forward-deployed.html)
- **Where:** remote, from Ho Chi Minh City. I work in English

[Email me what you need](mailto:hungduong150698@gmail.com?subject=.NET%20backend%20help&body=Hi%20Hung%2C%0A%0AWhat%20we%20need%20%28a%20part-time%20engineer%2C%20one%20bug%20fixed%2C%20a%20review%29%3A%20%0AWhat%20the%20app%20is%20built%20with%2C%20if%20you%20know%3A%20%0AWhen%20we%20would%20like%20to%20start%3A%20%0A)

hungduong150698@gmail.com. I reply to every email within one working day. Did we meet on Upwork? Then please keep writing to me there. Rather talk first? [Book a 30-min call](https://calendar.google.com/calendar/appointments/schedules/AcZssZ3cji4v46nj5j80hspZmGvLMP129gercpRCP8eV1KLiZqMRVv5ztXBoXTqFyh6J41Hl6kdbFwEH). Not ready to hire? [Send me one file for a free first look](https://hunggithubuser.github.io/reliable-backend/review.html#free).

## Check my work before you write

This service is new, so I have no client reviews to show. You can check these instead:

- **Four problems found in Microsoft's demo shop, eShop.** One of them: 10 items in stock, an order of 2, and the same "order paid" message handled twice. 6 items are left, not 8. The [report and ten tests](https://github.com/HungGithubUser/eshop-reliability-review) are public. It is my own project, made with AI tools; Microsoft did not order it. There is also an [open pull request by someone else](https://github.com/dotnet/eShop/pull/1138) that proposes a fix for each of them. On 25 December 2026 it was not merged, and the eShop team had not replied.
- **One payment bug, before and after the fix.** A customer pays 50.00 once, and the order shows 100.00 paid. The same 35 tests: 1 fails before the fix, 0 after. I built [this Ruby on Rails example](https://github.com/HungGithubUser/rails-payment-webhook-bugfix) to show the method. It is not client work, and AI tools helped write it.
- **A .NET order service.** [reliable-orders](https://github.com/HungGithubUser/reliable-orders) is built so that no message is lost and a message that arrives twice counts once. Its tests run against a real PostgreSQL and Kafka. It is my own sample, and AI tools helped write it.

## What you can hire me for

### Part-time .NET engineer

An extra .NET developer for 15–20 hours a week, without hiring. You deal with me directly, and I do not subcontract. You get small pull requests, tests for what I change, and a short written update every day I work. Ask me for the first possible start date.

€40/hour, so €600–800 a week · monthly · [Ask if I am available](mailto:hungduong150698@gmail.com?subject=Part-time%20.NET%20developer&body=Hi%20Hung%2C%0A%0AThe%20project%20and%20stack%3A%20%0AHours%20per%20week%3A%20%0AStart%20date%3A%20%0A)

### One bug fixed

Tell me what goes wrong; you do not need to know the cause. You get a test that fails because of the bug, the fix, and a short note: the cause, the result of your other tests if they can be run, and what I did not check. I take .NET (C#), Ruby on Rails, Node.js/TypeScript and PostgreSQL, but not the old .NET Framework 4.x. If I cannot reproduce the bug, I tell you what I tried, cancel the order, and you get my full price back; Upwork may keep its own client fee.

$60 if you can trigger it every time (3 days) · $150 if it only happens sometimes (10 days, or 5 if I may use AI tools) · $300 across two services (14 days, or 7 if I may use AI tools) · [How it works and an example](https://hunggithubuser.github.io/reliable-backend/bugfix.html)

### One-week review of a .NET service

Your system loses, duplicates or reorders messages and nobody knows where. You get a written report with the fixes in order of priority. It takes one week; two weeks if you do not want AI tools used on your code. Want the fixes done too? €40/hour, scoped from the report.

€450 fixed · no useful findings, no fee · [How it works](https://hunggithubuser.github.io/reliable-backend/review.html) · [See a sample report](https://hunggithubuser.github.io/reliable-backend/sample-review.html)

### One-week check of an AI integration

Your AI feature writes to an older system. I read and test the .NET or TypeScript code between the two: repeats, timeouts, crashes and wrong AI answers. You get a written report. It takes one week; two weeks if you do not want AI tools used on your code.

€450 fixed · no useful findings, no fee · [How it works](https://hunggithubuser.github.io/reliable-backend/forward-deployed.html) · [See a sample report](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html)

### PostgreSQL help for .NET and Rails teams

Updates that vanish, rows written twice, connection pool errors, slow queries: I find the cause in your code and SQL and give you the smallest fix.

one bug from $60, reviews €180 or €450 · [How it works](https://hunggithubuser.github.io/reliable-backend/postgresql.html)

**I am not the right person** if you need someone full-time, 24/7 cover, a database administrator or a security review.

Are you a developer? [Send me one consumer, handler or outbox relay for a free first look](https://hunggithubuser.github.io/reliable-backend/review.html#free): a short written reply within 3 working days, no call, up to 4 a month.

## Selected work

- **My current job** (a Dutch product company): an event-sourced platform in .NET and PostgreSQL.
- **Refund fraud detection** (Thoughtworks, Australian energy retailer): backend lead; .NET microservices consume CRM events through Kafka and score them in a recoverable pipeline. This automated the manual review work of about two full-time people.
- **Car booking and cancellation** (Ascenda, travel and loyalty platform): a traceable event-driven transaction model in Ruby on Rails, Kafka and PostgreSQL. I also reduced the flight payment error rate.
- **From a monolith towards microservices** (Ansarada, Australian SaaS).

C# · .NET · ASP.NET Core · EF Core · Marten · Ruby on Rails · Kafka · PostgreSQL · SQL Server · AWS · Docker · Kubernetes. I know RabbitMQ from my own tests and articles, not from a paid job.

## What happens after you write

1. [Email me](mailto:hungduong150698@gmail.com?subject=.NET%20backend%20help) what you need. If something is broken: what goes wrong, and what you expected instead.
2. For a bug, first describe the problem without code; then I need a ZIP file of the code. For the one-week review I need a 30-minute call to start, and read-only access or a ZIP file. Please remove passwords and keys first. I never need production data or credentials, and I will sign an NDA. Has your developer left? Tell me where the code is kept (for example GitHub), and I will explain how to get me a copy. I do not take healthcare systems.
3. I use AI tools on your code only if you say yes first.
4. A bug fix you order and pay on Upwork before I start. A review you pay after delivery: I invoice it once you have the report.

## Writing

- [Customers charged twice? What to do today, step by step](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html)
- [Is the bug really fixed? Five questions to ask your developer](https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html)
- [The outbox pattern in .NET: complete code, tested by breaking it](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html)
- [Free PDF: The .NET Message Processing Reliability Checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html) (40 checks)

[All articles](https://hunggithubuser.github.io/reliable-backend/blog/), grouped by problem
