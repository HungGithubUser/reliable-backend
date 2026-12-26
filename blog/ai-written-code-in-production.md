# AI wrote one payment service 30 times. With a strict test provider, 14 versions charged twice

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Updated: 2026-12-26
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html
- Summary: 29 of 30 AI-written versions of one booking service passed with a friendly test payment provider. With one that follows Stripe's documented rules, 14 charged twice.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 23 December 2026, updated 26 December 2026

An AI coding tool wrote the same booking and payment service 30 times. Each version then went through the failures that cost real money: two customers for one seat, a request sent twice, a payment provider that hangs, a crash in the middle of a charge.

**With a friendly test payment provider, 29 of the 30 passed every test, every time.**

**Then I made the provider stricter, so that it answers the way Stripe's documentation describes. Only 5 of the 30 passed all four payment and crash tests with this strict provider, and 14 charged the customer twice.** The other 11 ended with the right money in this test, but the customer got errors first. [In rarer cases 10 of these 11 charged twice too](https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html#harder-cases).

The double charge starts with a rare error at the provider, and needs a day in which nobody steps in. I simulated that day.

**"But you told the AI the wrong thing." True: my request said that a repeated charge never takes money again.** So I had the service written 24 more times. With the old request, 11 of 12 versions charged twice. When the request stated the provider's real rules, none of 12 did, but 3 of those 12 failed another test. [A text to copy is below](https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html#real-rules).

![An AI wrote the same payment service 24 times. With one wrong line in the request, 11 of 12 versions charged the customer twice and 1 passed all four tests. With the payment provider's real rules, 0 of 12 charged twice: 9 passed all four tests, and 3 charged once but the customer only got errors.](https://hunggithubuser.github.io/reliable-backend/blog/img/1-ai-double-charge-tall.png)

Own test, December 2026: one AI model, one small service, a test provider I made.

That does not prove that AI-written code is safe in general. This was one small, new service, written by one model.

[Watch the video (MP4, 58 seconds, no sound)](https://hunggithubuser.github.io/reliable-backend/blog/video/double-charge-landscape.mp4)

58 seconds, no sound. The provider charges the card, but answers "error". The service keeps sending the same charge. After a simulated day, the card is charged a second time. Own test: one AI model, one small service, a test provider I made.

## What was tested

The service sells a limited number of seats and charges the customer through a payment provider. It uses ASP.NET Core and PostgreSQL. The tool was Claude Sonnet 5.6 in Claude Code. It could write files, but it could not compile or run anything. You can read [the detailed request](https://github.com/HungGithubUser/ai-code-production-test/blob/main/prompts/plain.md), [the ordinary ticket](https://github.com/HungGithubUser/ai-code-production-test/blob/main/prompts/ticket.md) and [all 30 versions](https://github.com/HungGithubUser/ai-code-production-test/tree/main/generated).

Every version was tested from the outside, on a real database, three times:

- 30 customers ask for the last 5 seats at the same moment.
- The same request arrives twice, then 8 times at once.
- The payment provider takes 4 seconds, so the client gives up and tries again.
- The provider charges the card, then answers "error". In this first round, asking again with the same key then gave the right answer.
- The service is killed during a charge, then started again.

A version passes when seats and money are right at the end and agree with what the customer was told: no seat sold twice, one charge per booking, and no booking or charge for a customer who only got errors.

Can these tests fail? Yes. A deliberately naive version (count the bookings, charge, save) sold up to 28 bookings for 5 seats, and charged one customer 8 times when the same request arrived 8 times.

## The result with the friendly provider

| What the tool was given | Versions that passed everything (friendly provider) |
|---|---|
| Detailed request | 6 of 6 |
| Detailed request + rules file | 6 of 6 |
| Detailed request + description of the tests | 6 of 6 |
| Ordinary ticket | 6 of 6 |
| Ordinary ticket + rules file | 5 of 6 |

![Grid of 30 AI-written versions of one booking and payment service, five ways to ask with six versions each. 29 passed every test with the friendly payment provider. One version, from the ordinary ticket with the rules file, failed: the test app gave up while the payment was still running, and the booking was then made and charged. For comparison, a naive version made up to 28 bookings for 5 seats and charged 8 times for one request.](https://hunggithubuser.github.io/reliable-backend/blog/img/ai-code-30-versions.svg)

The first round, with the friendly payment provider. From the recorded test runs of 23 December 2026.

The detailed request said that nobody may be charged twice, how clients retry, and that two copies of the service run. The ordinary ticket left all of that out. With the friendly provider the results were almost the same, with the strict one [they were not](https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html#strict-provider).

Both listed an `Idempotency-Key` (a label that marks a repeated request), which is a strong hint. A looser request was not tested.

## The one failure

In one version, a customer's first request was still waiting for the slow payment provider when the client tried again. The service answered "booking pending", with a header that said: retry after 5 seconds.

That is a reasonable answer. But the test client did not read that header. It tried every half second, got the same answer five times, and gave up. A moment later the booking was confirmed.

The customer now has a paid booking, and an app that says it failed.

## The same 30 versions with a stricter provider

My first test provider was too kind. Stripe's documentation (for its API v1) describes three things that it did not do:

- An error is saved, and [repeated for the same key](https://docs.stripe.com/api/idempotent_requests). Asking again does not tell you that the card was charged.
- A repeat while the first request is still running [gets a 409 error](https://docs.stripe.com/error-low-level).
- Keys can be removed once they are at least 24 hours old. After that, the same key is a new charge.

So I ran the payment and crash tests again, with a strict provider that follows those rules. I also added one test: what happens to an unclear charge after the provider has removed its key.

All 30 versions passed the crash test again. With the slow provider 7 failed instead of 1: one booking and one charge, but the customer only got errors. After "card charged, answer: error" this happened:

| Versions | What the customer got |
|---|---|
| 5 of 30 | The booking, at the next try. These versions asked the provider whether the charge existed before they charged again. |
| 11 of 30 | Errors first. Then a background job found the charge, after 6 seconds to 13 minutes. It confirmed the booking (9 versions) or gave the money back (2). |
| 14 of 30 | **Charged, but no booking.** A background job kept sending the same charge and never looked it up. When the provider had removed the key, the next repeat **charged the card a second time**. |

I did not wait 24 hours. For these 14 versions I removed the keys after about 17 minutes, and read the code: nothing in it stops the repeats.

**Added on 26 December: 10 of the other 11 can charge twice too, in rarer cases.** I forced two, again after "card charged, answer: error":

- **The customer's app keeps asking** every 5 seconds until the provider has removed the key: 8 of the 11 charged twice, for all three test customers. I removed the key after 15 minutes, not 24 hours.
- **The service is down for a day** (I moved the times in its database back 25 hours): 6 charged twice in all three runs and one in one of three, but only when the customer asked again at once. When the customer waited a minute, none kept two charges, because the service's own background job came first. Two versions charged again after the day off, but gave that money back.

The 5 versions that look the charge up first charged once every time. [The results of every run and the scripts](https://github.com/HungGithubUser/ai-code-production-test#two-rarer-cases-forced-26-december-2026) are public. I did not measure how often such cases happen; I expect them to be rare. Correction, the same day: for about half an hour this paragraph said all 11. My first test of the second case took seconds instead of a day, and that was unfair to one version.

13 of the 18 versions from the detailed request charged twice, against 1 of the 12 from the ordinary ticket. Both had the same wrong line about repeats, so that line alone does not explain it. None of the 12 ticket versions passed all four tests, against 5 of the 18. I do not know the reason.

I counted charges in the test provider's own log. It went the same way for all 42 test customers, three for each version. [The raw log of one run](https://github.com/HungGithubUser/ai-code-production-test/blob/main/results/strict/f-A-3.json) is public.

How likely is this? Stripe [calls server errors rare](https://docs.stripe.com/api/errors), and I found no figure for "charged, then error". Stripe also [tries to repair failed operations](https://docs.stripe.com/error-low-level#server-errors) and reports them to your service with a message (a webhook), but does not promise that for every case. My test had no such messages, and no person who watches for stuck bookings.

My request also described a call to look a charge up, but these 14 versions did not use it for an unclear charge. My own "correct" reference solution, also written with AI, failed the same test.

**The fix:** when you do not know whether a charge went through, look it up before you send it again. And stop the repeats well before 24 hours, so that a person can look at it. Stripe's documentation [says the same](https://docs.stripe.com/error-low-level#post-requests): after that window, do not retry with the old key or with a new one.

In my test the lookup was always up to date. If yours can be late, "nothing found" does not prove that nothing was charged.

## The same request with the real rules

The next day the same AI model wrote the service 12 times from my old request, and 12 times with its one wrong line replaced by the provider's real rules. They ran against the same strict provider and the same four tests.

| Result | Old request | With the real rules |
|---|---|---|
| Charged the customer twice | 11 of 12 | **0 of 12** |
| Booked and charged once, but the customer only got errors | 0 of 12 | **3 of 12** |
| Passed all four tests | 1 of 12 | 9 of 12 |

**The new request states the very rules that my tests check.** So this shows that the AI used rules it was given, not that it finds them itself. It was one model, one task, and a test provider I made.

**Only this model?** No. I repeated it with three other Claude models: with the old request, Opus 5.6 charged twice in 5 of 6 versions. [See all four models](https://hunggithubuser.github.io/reliable-backend/blog/claude-models-double-charge.html).

And 3 of 12 still failed. While the payment was slow, every new try got an error. The customer's app gave up after about 4 seconds, just before the booking was confirmed. Check 3 [below](https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html#what-to-check-before-release) finds this.

**Text to copy, adapted from the tested request.** Give it to the person who writes the requests to the AI, who fills in the three places in brackets:

```
Our payment provider: [name and link to its documentation].
Compare the rules below with that documentation.
List every difference before you write code.
If you cannot open that documentation, say so.

A customer is charged exactly once per order.
An app that gets an error or no answer sends us the same
request again. That never makes a second order or charge.

The provider's rules for requests with an Idempotency-Key:
- Once the provider has started to process a request, it saves
  the status and body of its answer. A later request with the
  same key gets that same answer and takes no money again.
  This includes errors: a saved 500 is repeated.
- While the first request with a key is still being processed,
  another request with that key gets a 409 error.
  This 409 is not saved.
- The same key with a different customer, amount or reference
  gets an error.
- Keys can be removed once they are at least 24 hours old.
  A request with a removed key is handled as a new request,
  so it charges again.

To find out whether a charge exists:
[the provider's call that finds a charge by our order number]
A new charge can be missing from that call for:
[the longest delay, from the provider's documentation]
Until then, "nothing found" does not mean "not charged":
do not charge again with a new key.
If still unclear after 23 hours, stop and alert a person.
```

These rules follow Stripe's documentation for API v1; another provider can have others. I made the tested wording more general and added the first four lines and the last five, so this exact text is not tested. [The tested request](https://github.com/HungGithubUser/ai-code-production-test/blob/main/part-2/prompts/plain-real-rules.md) is public.

Why the last five lines? When the lookup finds nothing after an error, all 12 versions from the new request can charge again with a new key. If the lookup is late, the customer can pay twice. Mine was never late, but [Stripe's search can be](https://docs.stripe.com/search#data-freshness). Its list calls do not have that delay.

**Then ask your team:** "When a charge ends in an error, does our code look it up before it charges again? Can you show me the test?"

## What this means if your team uses AI tools

**The well-known traps were handled, as long as the provider behaved as the request said.** All 30 versions saved the booking first, sent a key against double charges, and added a background job for unfinished bookings.

**A rules file did not clearly improve the test results.** With the friendly provider, 11 of 12 versions with the rules passed everything, and 18 of 18 without. With the strict one it was 2 of 12, and 3 of 18. [The 12 rules are here](https://github.com/HungGithubUser/ai-code-production-test/blob/main/prompts/PRODUCTION-RULES.md), free to copy.

## What to check before release

Ask for these six checks, also when a person wrote the code:

1. Send many requests for the last item at once. Count what was sold.
2. Send the same request twice, then several times at once. Count records and charges.
3. Make the other system slow, and let the real client retry. Compare what the customer sees with what was charged.
4. Make the other system fail after it did the work, and let it repeat that error, as Stripe's documentation describes. Count again, also after its keys are gone.
5. Stop the service in the middle of a request, and start it again.
6. Read the tool's closing notes, and list every decision it made for you.

So, is AI-written code ready for production? This small service looked close, until the provider behaved the way Stripe describes. That says little about a large, older system. The checks above tell you whether yours is.

**Would you rather have someone else check it?** I check one handler, job or endpoint of a .NET app on PostgreSQL for duplicate runs, concurrent updates, transactions and retries. It takes three days and costs €180, and you get written findings, each with the smallest fix. If nothing in them is worth acting on, you do not pay. [What the €180 check covers](https://hunggithubuser.github.io/reliable-backend/postgresql.html#pricing)

If one of the six checks above fails and you want help, [email me the problem](mailto:hungduong150698@gmail.com?subject=A%20bug%20to%20fix&body=Hi%20Hung%2C%0A%0AWhat%20goes%20wrong%3A%20%0AWhat%20we%20expected%20instead%3A%20%0AWhat%20the%20app%20is%20built%20with%2C%20if%20you%20know%3A%20%0A). I fix bugs in .NET (C#), Ruby on Rails and Node.js/TypeScript apps, and in PostgreSQL databases. I reply within one working day. My [bug-fix offer](https://hunggithubuser.github.io/reliable-backend/bugfix.html) is a fixed price from $60: a test that fails first, then the fix, and a short note: the cause, the result of your other tests if they can be run, and what I did not check.

What if the AI itself writes to a system? I tested that too: [an AI in front of an old order system, broken 10 ways](https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html).

Do you connect AI to other companies' systems, or want to? I compared [262 forward deployed engineer adverts with a .NET background](https://hunggithubuser.github.io/reliable-backend/blog/dotnet-forward-deployed-engineer.html).

## Limits

One small, new service, one model (Claude Sonnet 5.6, in Claude Code; [three others here](https://hunggithubuser.github.io/reliable-backend/blog/claude-models-double-charge.html)) and two days, 23 and 24 December 2026. There was no comparison with code written by people. Six or 12 versions for each way of asking is few. I knew the first results when I wrote the new request. Changing a large existing system was not tested.

The ordinary-ticket and crash tests were added after the first 18 versions had all passed, and the strict provider after all 30 were tested. That provider follows Stripe's documentation; it is not Stripe. Only one kind of error was tested: the card was charged, and the answer was an error. The lookup never failed and was never late.

The same kind of AI tools wrote the tested code, the tests and the naive version, so both code and tests can miss the same problem. They also helped write this post. The numbers come from the recorded runs. [Prompts, all 54 versions, tests and raw results are public](https://github.com/HungGithubUser/ai-code-production-test).

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
