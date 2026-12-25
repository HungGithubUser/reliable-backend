# Is the bug really fixed? Ask for the test that failed before

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html
- Summary: Ask for one test, run twice: it fails on the old code and passes on the new code. Five things to ask your developer for, without reading code.

Duong Quang Hung · 23 December 2026

You hired a developer to fix a bug. They say it's done. You click around and it looks fine. The trouble is that it looked fine most of the time before, too. Or this is the second fix, and the bug keeps coming back.

**Ask for one test, run twice: it fails on the old code and passes on the new code.** You don't need to read code to ask for it, and a good developer won't mind the question. Then check two things yourself: that the fix is live, and that old damage is repaired.

Clicking around can't replace that test. Some bugs show up only when two things happen at once, or when a database is briefly unavailable.

## What to ask for

**1. A test that failed before the fix.** Ask for two screenshots or logs: the test failing on the old code, and the same test, unchanged, passing on the new code. If it passes on both, it doesn't detect your bug. If the bug came and went, ask for many runs on both versions, and how many failed. One pass may be luck.

**2. A failure message that describes your problem.** "Expected 1 charge, found 2" is about your bug. "Test failed" may be about anything.

**3. The cause, in two sentences.** "I added a retry" is a change, not a cause. If nobody can say why it happened, it may only have become rarer.

**4. The result of all the other tests.** A fix for one failure can break the handling of another. If there are no other tests, ask what was tried by hand.

**5. What was not checked.** Every fix has limits. A developer who can name them has looked.

![Diagram: the same test is run twice. On the old code it fails with the message "Expected 1 charge, found 2". On the new code it passes. If it passes on both, it does not detect your bug. The question to ask: could this test pass while my customer still has the problem?](https://hunggithubuser.github.io/reliable-backend/blog/img/test-fails-then-passes.svg)

The two results to ask for, and the question to ask about the test.

## What the test doesn't tell you

- **Is the fix live?** The test usually runs on the developer's computer. Ask when the fix reached the version your customers use.
- **Is the old damage repaired?** A fix stops new cases. It doesn't refund a double charge or bring back a lost order. Ask for a list of wrong records, and for a backup before anyone changes them. Before you refund anyone on that list, [check both payments at your payment provider](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html): one may already be refunded, or there may be only one.
- **Has it stopped for real?** Look at your own records after the release, and for payments also at your payment provider. If the bug came about once a month, a quiet week says nothing.

## Why the first test may not be enough

Here is an example from my own sample order service. When the database was away for fifteen seconds, the whole service stopped. The first test cut the database off, waited, and checked that the service was still running. It failed on the old code, as it should.

But a service could pass that test by skipping every order that came in during the outage. It would be running, and those orders would be missing.

So the fix needed a second test, for the result. An order arrives while the database is frozen. When the database comes back, the order has to be there, with nothing skipped. That one checks what the business cares about.

The question to ask is: **could this test pass while my customer still has the problem?**

## When there is no such test

Sometimes a bug can't be reproduced. Then an honest answer is "I couldn't make it happen; this is what I tried, and this is what I need to go further." That is more useful than a fix nobody can check. Ask what the app will record from now on, so that the next case leaves a trace.

## Copy this into your next job post

> Please deliver the fix together with an automated test that fails on the current code and passes, unchanged, on the new code. Test with made-up data, and ask me before opening real customer data. Show me both results and the result of the other tests, explain the cause in two sentences, and tell me what you did not check. Tell me when the fix is live and which existing records are already wrong. If you can't reproduce the bug, tell me what you tried and what you need instead. I will share access and details privately.

* * *

Do you have a bug that keeps coming back? [Email me what goes wrong](mailto:hungduong150698@gmail.com?subject=A%20bug%20to%20fix&body=Hi%20Hung%2C%0A%0AWhat%20goes%20wrong%3A%20%0AWhat%20we%20expected%20instead%3A%20%0AWhat%20the%20app%20is%20built%20with%2C%20if%20you%20know%3A%20%0A) (hungduong150698@gmail.com). You do not need to know the cause. I fix bugs in .NET (C#), Ruby on Rails and Node.js/TypeScript apps, and in PostgreSQL databases. If yours is something else, or you do not know, ask. Please leave out customer names and card details. I reply within one working day.

My own [bug-fix offer](https://hunggithubuser.github.io/reliable-backend/bugfix.html) on Upwork works this way: a test that fails first, then the fix, and a short note: the cause, the result of your other tests if they can be run, and what I did not check. It costs $60 if you can make the bug happen every time, $150 if it only happens sometimes, $300 if it crosses two services. I do not put the fix live, so you also need someone who can. If I cannot reproduce it, I tell you what I tried, cancel the order, and you get my full price back; Upwork may keep its own client fee. For the technical version of the example, read [Fixing reliability findings in a .NET Kafka service](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html).

Written with AI tools.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
