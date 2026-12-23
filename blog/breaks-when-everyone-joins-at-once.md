# It works in testing and breaks when everyone joins at once

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html
- Summary: Your app works when you try it and fails for a few minutes when many people use it at once. What to write down, the likely causes, and a message to send your developer.

Duong Quang Hung · 23 December 2026

Your app works when you try it. Then a class starts, a sale opens or a reminder goes out, and for a few minutes people get errors, pages hang, or bookings go missing. Afterwards everything looks normal again.

Testing is usually one person doing one thing after another. Some faults only appear when two things overlap.

## What you can collect today

- **The numbers.** How many people were on when it broke? What number still works?
- **The exact time**, and what started then: an event, an email campaign, a release.
- **The error text.** Ask a user for a screenshot.
- **How long people waited** before the error.
- **What happened afterwards.** Did it recover by itself? Is any data wrong or missing?

Each pattern is a hint, not a diagnosis.

- **Errors after the same wait every time**, for example always about 3 or 30 seconds. Requests may be queuing for something limited and giving up.
- **It recovers by itself within minutes.** That also points to requests waiting for something limited.
- **No errors, but wrong data**: two people in one seat, stock that doesn't add up. Two changes may have overwritten each other.

## The likely causes

**1. Something limited is held too long.** An app has a small, fixed number of connections to its database. If each request keeps one while it waits for a slow outside service, such as a payment provider, the connections run out and everyone else waits.

**2. Two requests change the same record at the same moment.** Both read the old value and both save. One change is lost, and no error is shown.

**3. The server really is too small.** This happens, but check the first two before you pay for a bigger one. More copies of the app don't remove either cause. They can hide the first one for a while, until all copies together reach the database's own connection limit.

## An example from my own tests

This is a test, not a client's system. Thirty tasks start at once, like thirty requests arriving in the same second. The app has ten database connections. Each task makes a five-second call to a slow outside service, simulated here with a delay, and waits at most three seconds for a connection.

When a task kept its connection during the slow call, 20 of the 30 failed, all after three seconds. The other ten finished.

Then I changed one thing: the task makes the slow call first and takes a connection only for the moment it needs one. All 30 succeeded, in five seconds, with the same ten connections.

So the limit of ten was not the problem.

![Diagram of a test, not a client's system: 30 requests arrive at once and the app has 10 database connections. When each request holds its connection during a 5-second call to a slow outside service, 10 finish and 20 fail after 3 seconds. When the connection is taken only for the moment it is needed, all 30 succeed in 5 seconds with the same 10 connections.](https://hunggithubuser.github.io/reliable-backend/blog/img/thirty-requests-ten-connections.svg)

From my own test, not a client's system.

## Copy this into your job post or message

> Our app works with a few users and fails when about [number] use it at once. Attached: the times, the error text and what users were doing. Please reproduce it with an automated test that runs many requests at the same time and fails on the current code. Then fix the cause and show the same test passing. Tell me what the cause was in two sentences, and up to what load you tested.

* * *

Or send that message to me. My [bug-fix offer](https://www.upwork.com/services/product/2135322254013032113) is a fixed price from $60: a test that fails first, then the fix, and a short note on the cause. The technical version of the example is ["The connection pool has been exhausted", measured](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
