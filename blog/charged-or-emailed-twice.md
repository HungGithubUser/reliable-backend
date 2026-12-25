# Customers are charged or emailed twice: how to find out why

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Updated: 2026-12-24
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html
- Summary: Charged or emailed twice, with no error in the log? Usually the system did the same work twice. What to collect today and a message for your developer.

Duong Quang Hung · 23 December 2026

A customer writes: "You charged me twice." Another got the same confirmation email two times. Your developer finds no errors in the log.

**It usually means part of your system did the same work twice, and nothing noticed.** The likely causes are an automatic retry, a task that was delivered twice, or a double click. All three have the same cure: make the action safe to repeat.

You can narrow it down before anyone reads code. Below: what to collect today, and a message you can send to your developer. No developer to ask? [Email me what happens](mailto:hungduong150698@gmail.com?subject=Charged%20or%20emailed%20twice&body=Hi%20Hung%2C%0A%0AWhat%20happens%20twice%20%28charge%2C%20email%2C%20order%29%3A%20%0AHow%20many%20cases%2C%20and%20the%20exact%20times%20of%20one%20or%20two%3A%20%0AWhat%20the%20app%20is%20built%20with%2C%20if%20you%20know%3A%20%0A); I fix bugs like this for a fixed price.

## What you can collect today

Is your shop on Shopify or WooCommerce? Ask the platform's or payment plugin's support first: it may be a known problem. The rest of this page is for an app that was built for you.

First check in your payment provider's dashboard that both payments went through. A bank app may also show a [reserved payment that later disappears](https://stripe.com/us/resources/more/authorization-holds-explained). If both went through, refund one now; the cause can wait.

Then, for five to ten cases, write down:

- **Both records.** The two order numbers, payment IDs or email times.
- **The exact times**, to the second, with the time zone.
- **What the customer saw.** An error? A page that kept loading? Did they click again?
- **What else happened then.** A release, a restart, a slow period or an outage at a provider.

To work out what it costs you, count a month's duplicates and multiply by your own refund fee and support time per case.

## What the time between the two tells you

Each pattern is a hint, not a diagnosis.

- **Seconds apart, after an error or a long wait.** The system may have tried again by itself, or the customer clicked twice.
- **Right after a release or a restart.** Work that was interrupted may have been started again from the beginning.
- **The customer saw "failed", but the charge exists.** "Failed" may only have meant "no answer in time".

## The likely causes

**1. An automatic retry.** When a call to another system fails or is slow, most software tries again. For "charge the card" that is only safe if the first try really did nothing.

**2. The same task delivered twice.** Systems pass tasks to each other through a queue, a waiting list for work. Most queues promise that a task arrives at least once, so it may arrive twice. A background job that is cut off by a restart is usually run again.

**3. A double click or a resubmitted form.**

For your developer: the [crash map](https://hunggithubuser.github.io/reliable-backend/blog/crash-map.html) shows where a restart in the middle of a task leads to a second charge.

## The cure: make the action safe to repeat

Each order gets a unique key when the customer starts it. Every retry or second click carries the same key. Your system uses it to refuse a second order, and passes it on to the payment provider, so that the provider refuses a second charge ([Stripe, for example, supports this](https://docs.stripe.com/api/idempotent_requests)).

## An example from my own tests: one call, four orders

This is a test service I built, not a client's system. A program places one order; a charge or an email is doubled the same way. The server saves the order and then answers "temporarily unavailable". The program uses Microsoft's standard retry settings for .NET, unchanged.

- **The server always gives that answer: four orders.** The program was told the call had failed, after 9.81 and 8.34 seconds in two runs. Someone who sees "failed" and tries again makes at least a fifth.
- **The server gives that answer only once: two orders.** The program saw a normal success. Nothing in the reply said that another order existed.
- **Each request carries a unique key, and the server refuses a second order with the same key: one order**, in the same test as the first.

The last two used shorter waiting times to keep the test fast. The number of retries was the standard one.

![Diagram of a test on my own test service. Without a unique key, one call is tried four times; each time the server saves the order and then answers "temporarily unavailable", so four orders exist. With a unique key carried by every attempt, the server refuses a second order with the same key and one order exists.](https://hunggithubuser.github.io/reliable-backend/blog/img/one-call-four-orders.svg)

From my own test service, not a client's system.

## Copy this into your job post or message

> Some customers are charged (or emailed) twice. I have [number] cases with record IDs and exact times, and will share them privately. Please find the cause and show it with an automated test that creates the duplicate on the current code and passes after the fix. Tell me which duplicates the fix prevents and which it does not, and how to find the duplicates we already have.

* * *

**Or send that message to me:** [email me what happens](mailto:hungduong150698@gmail.com?subject=Charged%20or%20emailed%20twice&body=Hi%20Hung%2C%0A%0AWhat%20happens%20twice%20%28charge%2C%20email%2C%20order%29%3A%20%0AHow%20many%20cases%2C%20and%20the%20exact%20times%20of%20one%20or%20two%3A%20%0AWhat%20the%20app%20is%20built%20with%2C%20if%20you%20know%3A%20%0A) (hungduong150698@gmail.com). You do not need to know the cause. Please leave out customer names and card details. I fix bugs in .NET (C#), Ruby on Rails and Node.js/TypeScript apps, and in PostgreSQL databases. If yours is something else, or you do not know, ask, and I will tell you if I cannot help. I reply within one working day.

My [bug-fix offer](https://www.upwork.com/services/product/2135322254013032113) on Upwork has fixed prices:

- $60 if you can make the bug happen every time
- $150 if it only happens sometimes
- $300 if it involves two services

If I cannot reproduce the bug, I tell you what I tried, cancel the order, and you pay nothing. Otherwise you get a test that fails first, then the fix, and a short note: the cause, the result of your other tests if they can be run, and what I did not check.

The technical version of the example is [HttpClient retries and POST: an order per attempt](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html). A second, smaller constructed example, with the failing test and the fix: [a Rails payment webhook that credits an order twice](https://github.com/HungGithubUser/rails-payment-webhook-bugfix).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
