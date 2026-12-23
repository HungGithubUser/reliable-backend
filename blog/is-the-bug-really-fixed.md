# Is the bug really fixed? Ask for the test that failed before

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html
- Summary: A bug fix that looks fine may only have become rarer. Five things to ask your developer for, without reading code, starting with a test that failed before the fix.

Duong Quang Hung · 23 December 2026

You hired a developer to fix a bug. They say it's done. You click around and it looks fine. The trouble is that it looked fine most of the time before, too.

Some bugs show up only when two things happen at once, or when a database is briefly unavailable. Clicking around won't tell you whether those are gone. A test can, and you don't need to read code to ask for the right one.

## What to ask for

**1. A test that failed before the fix.** Ask for two screenshots or logs: the test failing on the old code, and passing on the new code. If it passes on both, it doesn't detect your bug.

**2. A failure message that describes your problem.** "Expected 1 charge, found 2" is about your bug. "Test failed" may be about anything.

**3. The cause, in two sentences.** "I added a retry" is a change, not a cause. If nobody can say why it happened, it may only have become rarer.

**4. The result of all the other tests.** A fix for one failure can break the handling of another.

**5. What was not checked.** Every fix has limits. A developer who can name them has looked.

![Diagram: the same test is run twice. On the old code it fails with the message "Expected 1 charge, found 2". On the new code it passes. If it passes on both, it does not detect your bug. The question to ask: could this test pass while my customer still has the problem?](https://hunggithubuser.github.io/reliable-backend/blog/img/test-fails-then-passes.svg)

The two results to ask for, and the question to ask about the test.

## Why the first test may not be enough

Here is an example from my own sample order service. When the database was away for fifteen seconds, the whole service stopped. The first test cut the database off, waited, and checked that the service was still running. It failed on the old code, as it should.

But a service could pass that test by putting every order it received during the outage aside and carrying on. It would be running, and those orders would be missing.

So the fix needed a second test, for the result. An order arrives while the database is frozen. When the database comes back, the order has to be there, with nothing put aside. That one checks what the business cares about.

The question to ask is: **could this test pass while my customer still has the problem?**

## When there is no such test

Sometimes a bug can't be reproduced. Then an honest answer is "I couldn't make it happen; this is what I tried, and this is what I need to go further." That is more useful than a fix nobody can check.

## Copy this into your next job post

> Please deliver the fix together with an automated test that fails on the current code and passes on the new code. Show me both results, explain the cause in two sentences, and tell me what you did not check. If you can't reproduce the bug, tell me what you tried and what you need instead.

* * *

My own [bug-fix offer](https://www.upwork.com/services/product/2135322254013032113) works this way: a test that fails first, then the fix, and a short note on the cause. For the technical version of the example, read [Fixing reliability findings in a .NET Kafka service](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
