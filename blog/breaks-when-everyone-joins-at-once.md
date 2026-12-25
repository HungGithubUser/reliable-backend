# It works in testing and breaks when everyone joins at once

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html
- Summary: Your app works when you test it and fails when many people join at once. Two faults to check before you pay for a bigger server, and what to write down.

Duong Quang Hung · 23 December 2026

Your app works when you try it. Then a class starts, a sale opens or a reminder goes out, and for a few minutes people get errors, pages hang, bookings go missing, or two people get the same seat. Afterwards everything looks normal again.

**Before you pay for a bigger server, check for two other faults:** requests that queue for something limited, and two people changing the same record at the same moment. You don't see them when you test alone, because they need two things to overlap.

Below: what to do today, what the pattern tells you, and how to judge a developer's answer.

## What to do today

- **Ask your developer or host to save the logs now, before you do the rest of this list.** These are the app's own record of errors, and some hosts delete them within days, or sooner when the app is busy. [Heroku, for example](https://devcenter.heroku.com/articles/logging), keeps at most 1,500 lines for a week, and on its newer platform none.
- **Look for people who paid and got nothing, or who share one seat.** Compare the payments in your payment provider's dashboard with the bookings or orders in your app, for the hour around the problem. Before you add a booking or refund anyone, check that the payment is completed, not pending or on hold, and not already refunded. Then look in your app again: the booking may have arrived late. [Stripe](https://docs.stripe.com/webhooks#automatic-retries) and [PayPal](https://developer.paypal.com/api/rest/webhooks/) can repeat a payment message for up to three days, so check for doubles again after that. Note each change you make.
- **Write down the numbers.** How many people were on when it broke? What number still works? What number do you need?
- **Write down the exact time**, with the time zone, and what started then: an event, an email campaign, a release.
- **Collect the error text**, how long people waited before it, and whether the app recovered by itself. A screenshot from a user helps; cover names and email addresses before you pass it on.

Is the next busy moment close? Send the reminder in batches, or open in groups. That lowers the peak, but it doesn't remove the fault. And don't tell people to "just try again" on a payment page: the first try may have gone through.

## What the pattern tells you

Each pattern is a hint, not a diagnosis.

- **Errors after the same wait every time**, for example always about 3 or 30 seconds. Requests may be queuing for something limited and giving up.
- **It recovers by itself within minutes.** That also points to requests waiting for something limited.
- **No errors, but wrong data**: two people in one seat, stock that doesn't add up. Two changes may have overwritten each other.

## The likely causes

**1. Something limited is held too long.** An app has a small, fixed number of connections to its database. If each request keeps one while it waits for a slow outside service, such as a payment provider, the connections run out and everyone else waits.

**2. Two requests change the same record at the same moment.** Both read the old value and both save. One change is lost, and no error is shown.

**3. The server really is too small.** This happens, but check the first two before you pay for a bigger one. More copies of the app don't remove either cause. They can hide the first one for a while, until all copies together reach the database's own connection limit.

## An example from my own tests: same limit, no failures

This is a test, not a client's system. Thirty tasks start at once, like thirty requests arriving in the same second. The app has ten database connections. Each task makes a five-second call to a slow outside service, simulated here with a delay, and waits at most three seconds for a connection.

- **The task keeps its connection during the slow call: 20 of the 30 failed**, all after three seconds. The other ten finished.
- **The task makes the slow call first, and takes a connection only for the moment it needs one: all 30 succeeded**, in five seconds, with the same ten connections.

So the limit of ten was not the problem.

![Diagram of a test, not a client's system: 30 requests arrive at once and the app has 10 database connections. When each request holds its connection during a 5-second call to a slow outside service, 10 finish and 20 fail after 3 seconds. When the connection is taken only for the moment it is needed, all 30 succeed in 5 seconds with the same 10 connections.](https://hunggithubuser.github.io/reliable-backend/blog/img/thirty-requests-ten-connections.svg)

From my own test, not a client's system.

## How to judge the answer

- **"We need a bigger server."** Ask what ran out, and for the measurement that shows it.
- **"We now check that the seat is free before we save."** Not enough: two requests can both check, both see a free seat, and both save. Ask what makes the second one fail.
- **"We no longer hold a database connection during the payment."** That can be the right fix, as in my test. Then ask: what happens when the payment succeeds and saving the booking fails?
- **"The test passes."** Ask how many requests ran at once, and whether the test checks the saved data as well as the errors.

Such a test belongs on a separate copy of the app, with a simulated payment service and emails switched off ([Stripe advises against load tests in its own test mode](https://docs.stripe.com/rate-limits)). On your live app it can cause the same outage, and real charges.

## Copy this into your job post or message

> Our app works with a few users and fails when about [number] use it at once. It must work with [number]. I have the times, the error text and what users were doing, and will share them privately. Please reproduce it on a separate copy of the app, with simulated payments and emails switched off, using an automated test that runs many requests at the same time and fails on the current code. Then fix the cause and show the same test passing. Tell me what the cause was in two sentences, up to what load you tested, and which existing records may be wrong.

* * *

**Or ask me to find and fix the bug:** [email me what happens](mailto:hungduong150698@gmail.com?subject=Breaks%20when%20many%20people%20join&body=Hi%20Hung%2C%0A%0AWhat%20goes%20wrong%2C%20and%20how%20many%20people%20were%20on%3A%20%0AHow%20many%20it%20must%20handle%3A%20%0AWhat%20the%20app%20is%20built%20with%2C%20if%20you%20know%3A%20%0A) (hungduong150698@gmail.com). You do not need to know the cause. I fix bugs in .NET (C#), Ruby on Rails and Node.js/TypeScript apps, and in PostgreSQL databases. If yours is something else, or you do not know, ask, and I will tell you if I cannot help. Please leave out customer names and card details. I reply within one working day.

My [bug-fix offer](https://hunggithubuser.github.io/reliable-backend/bugfix.html) on Upwork has fixed prices: $60 if you can make the bug happen every time, $150 if it only happens sometimes, $300 if it crosses two services. I do not do load testing, so I do not promise a number of users, and I do not put the fix live, so you also need someone who can. If I cannot reproduce the bug, I tell you what I tried, cancel the order, and you get my full price back; Upwork may keep its own client fee. You get a test that fails first, then the fix, and a short note: the cause, the result of your other tests if they can be run, and what I did not check. The technical version of the example is ["The connection pool has been exhausted", measured](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
