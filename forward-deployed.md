# Your AI feature will soon write to a real system. Check what happens when it goes wrong

Markdown version of https://hunggithubuser.github.io/reliable-backend/forward-deployed.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/forward-deployed.html
- Summary: A one-week, fixed-price check of the code between an AI feature and one older system: repeats, timeouts, crashes and wrong AI answers. Written report. No useful findings, no fee.

I read and test the .NET or TypeScript code between one AI feature and one older system. One week, €450 fixed, a written report. No useful findings, no fee: you decide what is useful.

[Ask for a check](mailto:hungduong150698@gmail.com?subject=AI%20integration%20check&body=Hi%20Hung%2C%0A%0AWhat%20the%20AI%20feature%20does%3A%20%0AWhich%20system%20it%20writes%20to%3A%20%0AWhat%20it%20is%20built%20with%3A%20%0AWhen%20it%20goes%20live%3A%20%0A) [Book a 30-min call](https://calendar.google.com/calendar/appointments/schedules/AcZssZ3cji4v46nj5j80hspZmGvLMP129gercpRCP8eV1KLiZqMRVv5ztXBoXTqFyh6J41Hl6kdbFwEH)

Or write to hungduong150698@gmail.com. I reply to every email within one working day.  
Not ready to order? [Send me the one file that calls the other system](mailto:hungduong150698@gmail.com?subject=Free%20first%20look%20at%20one%20file&body=Hi%20Hung%2C%0A%0AI%20attach%20the%20file%20that%20calls%20the%20other%20system.%20I%20may%20share%20it%2C%20and%20it%20has%20no%20names%20or%20secrets.%0AWhat%20the%20AI%20feature%20does%3A%20%0AWhich%20system%20it%20writes%20to%3A%20%0A). You get a short written reply within 3 working days, free, up to 4 a month.

![Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/hung.jpg)

**You work with me directly.** Duong Quang Hung, .NET backend engineer in Ho Chi Minh City, formerly a backend lead at an international software consultancy. [More about me](https://hunggithubuser.github.io/reliable-backend/en.html)

## What goes wrong

I built an example: an AI reads order emails, and code enters the orders in an old order system. Then I broke it on purpose. My own demo, not client work. [All results and the code](https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html). [Try it in your browser: switch one check off](https://hunggithubuser.github.io/reliable-backend/blog/try-ai-order-emails.html).

| What happens | What it did in the demo |
|---|---|
| The AI's answer looks fine, but is wrong | 30 invented emails, read three times by one model: one order was entered wrongly in one of the three runs, none was lost. Each time, 19 to 21 emails went to a person |
| The old system saves the order, but its answer never arrives | Without the protection: 2 orders in 50 of 50 forced runs. With it: 1 order in 50 of 50 |
| The same email arrives twice, or the program stops halfway | Without the protection: 11 orders from one email that arrived 11 times, and a lost order when the program was stopped before sending. With it: 1 order each time. 50 forced runs of each |

**What one finding looks like.** This one is from the same demo, with one protection taken out:

| **What** | The old system can answer "OK" and put an error behind it. The code reads only the "OK" |
|---|---|
| **Impact** | The order is marked as entered, but the old system never saved it. Nobody gets a message |
| **Evidence** | A test that forces this answer: the order was lost in 50 of 50 runs. With the fix, a person got the email in 50 of 50 |
| **Fix** | Read the whole answer. If it is not exactly "OK" and an order number, give the email to a person |

In your report, each finding also has a severity and the hours to fix it. [Read a full sample report](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html), on an invented service.

## Do you need this at all?

**No, if:**

- **The AI only drafts, and a person checks and enters everything.** That person is your protection.
- **A mistake is cheap and easy to undo.** Start with a few users and watch.
- **Your team already has tests** for a repeated request, a lost answer, a crash halfway and a wrong AI answer. Run those instead.
- **Nothing is built yet.** First write down what the AI may do alone.
- **You want to know how often the model is right.** Collect examples with the right answers and count. I do not measure that here.
- **You need someone at your office, or full-time.** I work remotely, 15–20 hours a week. A few days on site a year may be possible: ask first.

**Probably yes, if** the AI's answer changes orders, stock, bookings or money without a person looking, and nobody has tried a timeout or a repeat yet.

## What you get

€450 · one week

Two weeks if you do not want AI tools used on your code. One AI feature, one system it writes to, and the code between them. If yours is bigger, we agree on the part I check before you order.

1. **A 30-minute call.** I get read-only access to the code and configuration, with passwords and keys removed. No production data.
2. **I follow one request** from the AI's answer to the saved record: what if a step is slow, down, repeated, wrong or stops halfway?
3. **I try to break the riskiest part.** Serious findings get a failing test where your setup allows it, otherwise a step-by-step scenario. Tests use saved or invented AI answers, so they need no key to your AI service.
4. **You get the report:** a one-table summary, each finding with its severity and smallest fix, and a fix list estimated in hours. Then a 30-minute walkthrough call. The report shows the problems I found. It does not prove that there are no others.

**No useful findings, no fee.** If the report contains nothing you think is worth acting on, tell me why and you do not pay. You are invoiced after delivery. Going live soon? Put the date in your mail. I answer with the first possible start date, and I tell you if the report would come too late. The time counts from the date we agree, once I can open your code.

Want the fixes done too? €40/hour, scoped from the report.

[Ask for a check](mailto:hungduong150698@gmail.com?subject=AI%20integration%20check&body=Hi%20Hung%2C%0A%0AWhat%20the%20AI%20feature%20does%3A%20%0AWhich%20system%20it%20writes%20to%3A%20%0AWhat%20it%20is%20built%20with%3A%20%0AWhen%20it%20goes%20live%3A%20%0A)

**Free first step:** send me the one file that calls the other system. Within 3 working days you get a short written reply with the failure cases I see in it. Up to 4 a month, counted with [my other free looks](https://hunggithubuser.github.io/reliable-backend/review.html#free). Send only code you may share, without names and secrets.

**Does someone else decide? Copy this text for them**

I would like an outside check of the code between our AI feature and the system it writes to: what happens when an answer is wrong, late, lost or repeated. It takes one week (two weeks without AI tools) and costs €450, invoiced after we have the report. If nothing in the report is worth acting on, we do not pay. We get a written report: each finding with its severity and the smallest fix, and a fix list estimated in hours. From us it needs a 30-minute call to start, read-only access to the code and configuration, and a 30-minute call at the end. It needs no production data. The reviewer is Duong Quang Hung, a .NET backend engineer who works from Vietnam, will sign an NDA, and uses AI tools on our code only if we say yes first. It is a new service, without clients to name yet: https://hunggithubuser.github.io/reliable-backend/forward-deployed.html

## What I can show

**In paid work** I designed and built refund fraud detection at an international software consultancy: it takes a CRM's refund requests from Kafka and sends the decisions back. At a travel and loyalty platform I led an AI project that converts flight booking data into structured records, and built an admin platform on top of legacy databases. Earlier, as an intern at an industrial company, I built a warehouse and shop-floor system integrated with SAP.

This check is a new service, so I have no client to name for it. Look at my own projects instead. They are made with AI tools and are not client work:

- **AI-written code, tested:** [30 versions of one payment service](https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html). With a strict test provider, 14 charged the customer twice.
- **Two systems connected:** [one paid shop order becomes one print job](https://github.com/HungGithubUser/shop-order-sample), or the owner gets a message. The printer is a stand-in.
- **A report:** [a full sample of this check](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html), on an invented TypeScript service. An older sample in .NET: [the review of my own order service](https://hunggithubuser.github.io/reliable-backend/sample-review.html).

Some companies call this forward deployed engineering. I have not had that job title. I do the backend part: integration, failure handling, tests.

## Questions

**Do you use AI tools on our code?**

Only if you say yes first. With AI tools, parts of your code are sent to the tool's provider, which may keep them under its own terms. I cannot delete those. If you say no, or say nothing, I work without them, and the check takes two weeks. Either way I check every finding myself.

**Which technology do you cover?**

.NET (Core and Framework) or TypeScript/Node.js, with PostgreSQL or SQL Server. I do not check Python code.

**Will you sign an NDA?**

Yes. I work alone, from Vietnam, and do not subcontract. I delete my copy of your code after the check.

**What do you not do?**

Security reviews, load testing, infrastructure work and healthcare systems. I also do not put anything live.
