# Is AI-written code ready for production? 30 versions of one payment service, tested

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html
- Summary: 29 of 30 AI-written versions of one small booking service passed tests for overbooking, double charges and crashes. What the one failure shows.

Duong Quang Hung · 23 December 2026

An AI coding tool wrote the same booking and payment service 30 times. Each version then went through the failures that cost real money: two customers for one seat, a request sent twice, a payment provider that hangs, a crash in the middle of a charge.

**29 of the 30 passed every test, every time.** The one that failed is the most useful part of this post.

That does not prove that AI-written code is safe in general. This was one small, new service, written by one model. It does show which risks are left when the code itself is good, and how to test for them.

## What was tested

The service sells a limited number of seats and charges the customer through a payment provider. It uses ASP.NET Core and PostgreSQL. The tool could write files, but it could not compile or run anything.

Every version was tested from the outside, on a real database, three times:

- 30 customers ask for the last 5 seats at the same moment.
- The same request arrives twice, then 8 times at once.
- The payment provider takes 4 seconds, so the client gives up and tries again.
- The provider charges the card, then answers "error".
- The service is killed during a charge, then started again.

A version passes when seats and money are right at the end and agree with what the customer was told: no seat sold twice, one charge per booking, and no booking or charge for a customer who only got errors.

Can these tests fail? Yes. A deliberately naive version (count the bookings, charge, save) sold up to 28 bookings for 5 seats, and charged one customer 8 times when the same request arrived 8 times.

## The result

| What the tool was given | Versions that passed everything |
|---|---|
| Detailed request | 6 of 6 |
| Detailed request + rules file | 6 of 6 |
| Detailed request + description of the tests | 6 of 6 |
| Ordinary ticket | 6 of 6 |
| Ordinary ticket + rules file | 5 of 6 |

![Grid of 30 AI-written versions of one booking and payment service, five ways to ask with six versions each. 29 passed every test. One version, from the ordinary ticket with the rules file, failed: the test app gave up while the payment was still running, and the booking was then made and charged. For comparison, a naive version made up to 28 bookings for 5 seats and charged 8 times for one request.](https://hunggithubuser.github.io/reliable-backend/blog/img/ai-code-30-versions.svg)

From the recorded test runs of 23 December 2026.

The detailed request said that nobody may be charged twice, how clients retry, and that two copies of the service run. The ordinary ticket left all of that out. It made no difference here.

One warning about that ticket: it still listed an `Idempotency-Key` header (a label that marks a repeated request) and included the payment provider's documentation. Those are strong hints. A looser request, such as "build me a booking API", was not tested.

## The one failure

In one version, a customer's first request was still waiting for the slow payment provider when the client tried again. The service answered "booking pending", with a header that said: retry after 5 seconds.

That is a reasonable answer. But the test client did not read that header. It tried every half second, got the same answer five times, and gave up. A moment later the booking was confirmed. The card had already been charged.

The customer now has a paid booking, and an app that says it failed. Some people would book again.

Is that the client's fault? Partly. When it asked once more, 6 seconds later, it got the right answer in all three runs. But the ticket never said how clients retry, so the tool had to guess, and its guess did not fit. You will not find that by reading one side of the code. You find it by running both together while something is slow.

## What this means if your team uses AI tools

**The well-known traps were handled, in this service.** All 30 versions saved the booking before charging, sent the provider a key so that a repeated call could not charge again, and added a background job for unfinished bookings. Neither the detailed request nor the ordinary ticket asked for that job.

**The decisions were still open.** The version that failed even said so in its closing note: a customer can be charged after getting an error. Another version chose the opposite, and cancels and refunds. Both can be right. Somebody at your company should know which one you have.

**A rules file changed how the code was written. It did not improve the test results.** With the rules, all 12 versions let the database itself refuse one seat too many. Without them, all 18 locked the event in the database and then counted the bookings in application code. Both are sound, and both passed. The database rule also protects you from the next piece of code that writes to that table. [The 12 rules are here](https://github.com/HungGithubUser/ai-code-production-test/blob/main/prompts/PRODUCTION-RULES.md), free to copy.

## What to check before release

Ask for these six checks, also when a person wrote the code:

1. Send many requests for the last item at once. Count what was sold.
2. Send the same request twice, then several times at once. Count records and charges.
3. Make the other system slow, and let the real client retry. Compare what the customer sees with what was charged.
4. Make the other system fail after it did the work. Count again.
5. Stop the service in the middle of a request, and start it again.
6. Read the tool's closing notes, and list every decision it made for you.

So, is AI-written code ready for production? This small service was close. That says little about a large, older system. The checks above tell you whether yours is.

If one of them fails and you want help, [email me the problem](mailto:hungduong150698@gmail.com?subject=A%20bug%20to%20fix&body=Hi%20Hung%2C%0A%0AWhat%20goes%20wrong%3A%20%0AWhat%20we%20expected%20instead%3A%20%0AWhat%20the%20app%20is%20built%20with%2C%20if%20you%20know%3A%20%0A). I work on .NET (C#) apps and reply within one working day. My [bug-fix offer](https://www.upwork.com/services/product/2135322254013032113) is a fixed price from $60: a test that fails first, then the fix, and a short note: the cause, the result of your other tests if they can be run, and what I did not check.

## Limits

One small, new service, one model (Claude Sonnet 5.6, in Claude Code) and one day, 23 December 2026. There was no comparison with code written by people. Six versions for each way of asking is too few to rank them. Changing a large existing system is a different and harder job, and it was not tested. The ordinary-ticket and crash tests were added after the first 18 versions had all passed.

AI tools wrote the tested code, the tests and the naive version, and helped write this post. The numbers come from the recorded runs. [Prompts, all 30 versions, tests and raw results are public](https://github.com/HungGithubUser/ai-code-production-test).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
