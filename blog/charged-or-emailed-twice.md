# Customers are charged or emailed twice: how to find out why

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html
- Summary: A customer was charged twice or got the same email two times, and the log shows no errors. What to collect before anyone reads code, the likely causes, and a message to send your developer.

Duong Quang Hung · 23 December 2026

A customer writes: "You charged me twice." Another got the same confirmation email two times. Your developer finds no errors in the log.

It usually means part of your system did the same work twice, and nothing noticed. You can narrow it down before anyone reads code.

## What you can collect today

For five to ten cases, write down:

- **Both records.** The two order numbers, payment IDs or email times.
- **The exact times**, to the second, with the time zone.
- **What the customer saw.** An error? A page that kept loading? Did they click again?
- **What else happened then.** A release, a restart, a slow period or an outage at a provider.

Then look at the gap between the two. Each pattern is a hint, not a diagnosis.

- **Seconds apart, after an error or a long wait.** The system may have tried again by itself, or the customer clicked twice.
- **Right after a release or a restart.** Work that was interrupted may have been started again from the beginning.
- **The customer saw "failed", but the charge exists.** "Failed" may only have meant "no answer in time".

To work out what it costs you, count a month's duplicates and multiply by your own refund fee and support time per case.

## The likely causes

**1. An automatic retry.** When a call to another system fails or is slow, most software tries again. For "charge the card" that is only safe if the first try really did nothing.

**2. The same task delivered twice.** Systems pass tasks to each other through a queue, a waiting list for work. Most queues promise that a task arrives at least once, so it may arrive twice. A background job that is cut off by a restart is usually run again.

**3. A double click or a resubmitted form.**

The cure is the same for all three: the action must be safe to repeat. Each order gets a unique key when the customer starts it. Every retry or second click carries the same key, and the system refuses to create a second record with it.

## An example from my own tests

This is a test service I built, not a client's system. It places orders. A charge or an email is doubled the same way. A client program places one order. The server saves the order and then answers "temporarily unavailable". The client uses Microsoft's standard retry settings for .NET, unchanged.

The result of one call: four orders. The client was told the call had failed, after 9.81 and 8.34 seconds in two runs. Someone who sees "failed" and tries again makes at least a fifth.

When the server gave that answer only once, there were two orders, and the client saw a normal success. Nothing in the reply said that another order existed.

When each request carried a unique key and the server refused a second order with the same key, the same test ended with one order. These last two runs used shorter waiting times to keep the test fast. The number of retries was the standard one.

![Diagram of a test on my own test service. Without a unique key, one call is tried four times; each time the server saves the order and then answers "temporarily unavailable", so four orders exist. With a unique key carried by every attempt, the server refuses a second order with the same key and one order exists.](https://hunggithubuser.github.io/reliable-backend/blog/img/one-call-four-orders.svg)

From my own test service, not a client's system.

## Copy this into your job post or message

> Some customers are charged (or emailed) twice. Attached: [number] cases with record IDs and exact times. Please find the cause and show it with an automated test that creates the duplicate on the current code and passes after the fix. Tell me which duplicates the fix prevents and which it does not, and how to find the duplicates we already have.

* * *

Or send that message to me. My [bug-fix offer](https://www.upwork.com/services/product/2135322254013032113) is a fixed price from $60: a test that fails first, then the fix, and a short note on the cause. The technical version of the example is [HttpClient retries and POST: an order per attempt](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html). A second, smaller constructed example, with the failing test and the fix: [a Rails payment webhook that credits an order twice](https://github.com/HungGithubUser/rails-payment-webhook-bugfix).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
