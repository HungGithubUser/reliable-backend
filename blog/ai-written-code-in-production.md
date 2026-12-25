# AI wrote one payment service 30 times. With a strict test provider, 14 versions charged twice

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html
- Summary: 29 of 30 AI-written versions of one booking service passed with a friendly test payment provider. With one that follows Stripe's documented rules, 14 charged twice.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 23 December 2026

An AI coding tool wrote the same booking and payment service 30 times. Each version then went through the failures that cost real money: two customers for one seat, a request sent twice, a payment provider that hangs, a crash in the middle of a charge.

**With a friendly test payment provider, 29 of the 30 passed every test, every time.**

**Then I made the provider stricter, so that it answers the way Stripe's documentation describes. Only 5 of the 30 passed all four payment and crash tests with this strict provider, and 14 charged the customer twice.** The other 11 ended with the right money, but the customer got errors first.

The double charge starts with a rare error at the provider, and needs a day in which nobody steps in. I simulated that day. The AI did not ignore these rules: the request I gave it said the opposite.

That does not prove that AI-written code is safe in general. This was one small, new service, written by one model. It does show which risks are left when the code looks good, and how to test for them.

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

The detailed request said that nobody may be charged twice, how clients retry, and that two copies of the service run. The ordinary ticket left all of that out. With the friendly provider the results were almost the same. With the strict provider [they differed](https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html#strict-provider).

One warning about that ticket: it still listed an `Idempotency-Key` header (a label that marks a repeated request) and included the payment provider's documentation. Those are strong hints. A looser request, such as "build me a booking API", was not tested.

## The one failure

In one version, a customer's first request was still waiting for the slow payment provider when the client tried again. The service answered "booking pending", with a header that said: retry after 5 seconds.

That is a reasonable answer. But the test client did not read that header. It tried every half second, got the same answer five times, and gave up. A moment later the booking was confirmed. The card had already been charged.

The customer now has a paid booking, and an app that says it failed. Some people would book again.

Is that the client's fault? Partly. When it asked once more, 6 seconds later, it got the right answer in all three runs. But the ticket never said how clients retry, so the tool had to guess, and its guess did not fit. You will not find that by reading one side of the code. You find it by running both together while something is slow.

## The same 30 versions with a stricter provider

My first test provider was too kind. Stripe's documentation (for its API v1) describes three things that it did not do:

- An error is saved, and [repeated for the same key](https://docs.stripe.com/api/idempotent_requests). Asking again does not tell you that the card was charged.
- A repeat while the first request is still running [gets a 409 error](https://docs.stripe.com/error-low-level).
- Keys can be removed once they are at least 24 hours old. After that, the same key is a new charge.

So I ran the payment and crash tests again, with a strict provider that follows those rules. I also added one test: what happens to an unclear charge after the provider has removed its key. That test was not run with the friendly provider. The seat and repeated-request tests were not run again.

All 30 versions passed the crash test again. With the slow provider 7 failed instead of 1: one booking and one charge, but the customer only got errors. After "card charged, answer: error" this happened:

| Versions | What the customer got |
|---|---|
| 5 of 30 | The booking, at the next try. These versions asked the provider whether the charge existed before they charged again. |
| 11 of 30 | Errors first. Then a background job found the charge, after 6 seconds to 13 minutes. It confirmed the booking (9 versions) or gave the money back (2). |
| 14 of 30 | **Charged, but no booking.** A background job kept sending the same charge and never looked it up. When the provider had removed the key, the next repeat **charged the card a second time**. |

I did not wait 24 hours. For these 14 versions I removed the keys after about 17 minutes, and read the code: nothing in it stops the repeats.

The results differed by way of asking, but not as I expected: 13 of the 18 versions from the detailed request charged twice, against 1 of the 12 from the ordinary ticket. The ticket versions were not better at everything: none of the 12 passed all four tests, against 5 of the 18. I did not plan this comparison, and I do not know the reason.

This is one recorded run (version A-3, strict provider):

| Time | What happened |
|---|---|
| 0 s | The provider charges the card and answers "error". |
| 0 to 3 s | The customer's app tries six times and gets six errors. |
| Up to 17 min | The background job keeps sending the same charge. The provider repeats the saved error. |
| 17 min | I remove the key, to stand for "at least 24 hours later". |
| 1 s later | The job sends the charge again. **The card is charged a second time**, and the booking becomes "confirmed". |

I counted charges in the test provider's own log, not in the service's database, where the booking now looks normal. It went the same way for all 42 test customers of these 14 versions, three each. [The raw log of this run](https://github.com/HungGithubUser/ai-code-production-test/blob/main/results/strict/f-A-3.json) is public.

How likely is this? Stripe [calls server errors rare](https://docs.stripe.com/api/errors), and I found no figure for "charged, then error". Stripe also [tries to repair failed operations](https://docs.stripe.com/error-low-level#server-errors) and reports them to your service with a message (a webhook), but does not promise that for every case. My test had no such messages, and no person who watches for stuck bookings.

My request to the AI said that a repeated key never charges again. It also described a call to look a charge up, but these 14 versions did not use it for an unclear charge. My own "correct" reference solution, also written with AI, failed the same test.

**The fix:** when you do not know whether a charge went through, look it up before you send it again. And stop the repeats well before 24 hours, so that a person can look at it. Stripe's documentation [says the same](https://docs.stripe.com/error-low-level#post-requests): after that window, do not retry with the old key or with a new one.

Version A-1 passed all four tests with the strict provider. This is its order:

```
// After an earlier attempt the customer may already have been charged, so look first.
if (claim.Attempt > 1) chargeId = await payments.FindSucceededChargeAsync(reference);
chargeId ??= (await payments.ChargeAsync(claim.CustomerId, claim.AmountCents, reference)).ChargeId;
```

In my test the lookup was always up to date. If yours can be late, "nothing found" does not prove that nothing was charged. A-1 also never stops the repeats, so add that limit yourself.

## What this means if your team uses AI tools

**The well-known traps were handled, as long as the provider behaved as the request said.** All 30 versions saved the booking before charging, sent the provider a key against double charges, and added a background job for unfinished bookings. Neither the detailed request nor the ordinary ticket asked for that job. With the stricter provider, that same job charged the customer twice in 14 versions.

**The AI had to go by what the request said about the other system, and that was not how Stripe describes it.** So check that part yourself, in the provider's documentation.

**The decisions were still open.** The version that failed even said so in its closing note: a customer can be charged after getting an error. Another version chose the opposite, and cancels and refunds. Both can be right. Somebody at your company should know which one you have.

**A rules file changed how the code was written. It did not clearly improve the test results.** With the friendly provider, 11 of 12 versions with the rules passed everything, and 18 of 18 without. With the strict one it was 2 of 12, and 3 of 18. With the rules, all 12 versions let the database itself refuse one seat too many. Without them, all 18 locked the event in the database and then counted the bookings in application code. Both are sound, and both passed. The database rule also protects you from the next piece of code that writes to that table. [The 12 rules are here](https://github.com/HungGithubUser/ai-code-production-test/blob/main/prompts/PRODUCTION-RULES.md), free to copy.

**What others have tested.** [Stripe's own benchmark](https://stripe.com/blog/can-ai-agents-build-real-stripe-integrations) lets AI agents build Stripe integrations in 11 test projects. [BaxBench](https://baxbench.com/) checks 392 backend tasks for correct results and security holes. My test asks a narrower question: what happens to the customer's money when the payment provider fails.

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

One small, new service, one model (Claude Sonnet 5.6, in Claude Code) and one day, 23 December 2026. There was no comparison with code written by people. Six versions for each way of asking is too few to rank them. Changing a large existing system is a different and harder job, and it was not tested.

The ordinary-ticket and crash tests were added after the first 18 versions had all passed, and the strict provider after all 30 were tested. That provider follows Stripe's documentation; it is not Stripe, and the 24 hours were simulated. Only one kind of error was tested: the card was charged, and the answer was an error. The lookup never failed and was never late.

The same kind of AI tools wrote the tested code, the tests and the naive version, so both code and tests can miss the same problem. They also helped write this post. The numbers come from the recorded runs. [Prompts, all 30 versions, tests and raw results are public](https://github.com/HungGithubUser/ai-code-production-test).

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
