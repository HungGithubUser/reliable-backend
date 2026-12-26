# Is the bug really fixed? Five questions to ask your developer

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Updated: 2026-12-26
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html
- Summary: Your developer says it is fixed, again. Five questions with good and bad answers, a message to copy, and a ten-minute check without reading code.

Duong Quang Hung · 23 December 2026 · updated 26 December 2026

**Do not ask "is it fixed?" Ask "can you show me the same test, failing on the old code and passing on the new code?"** You do not need to read code for that. Then check two more things: is the fix live, and are the old wrong records repaired?

In a hurry? [Copy the message](https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html#message-to-your-developer) and send it now. Use the rest of this page when the answer comes.

Your own clicking is not enough. Some bugs only appear when two things happen at the same moment, so the app looks fine almost every time you try, before the fix and after it.

## Five questions, with good and bad answers

These answers are examples; they are not quotes from real people. A bad answer does not mean you have a bad developer. It means you should ask once more.

### 1. Can you show me the test, before and after the fix?

| Good answer | Bad answer |
|---|---|
| "Yes. On the old code it says: expected 1 charge, found 2. On the new code the same test passes. Here are both results." | "I tested it and it works now." |

A test is a small program that repeats your problem and checks the result. The picture shows how to read the two results.

![One test, run on the old code and on the new code. Old fails, new passes: this is the proof to ask for, if the failure describes your problem. Old passes, new passes: this proves nothing, the test does not notice your bug. Old not shown, new passes: you do not know yet, ask for the same test on the old code. Old fails, new fails: not fixed.](https://hunggithubuser.github.io/reliable-backend/blog/img/bug-fixed-read-two-results.svg)

Did you only get the "new" result? Ask for both.

**Did the bug only happen sometimes?** Then ask for many runs, and how many failed. If a test fails about 1 time in 10, ten good runs in a row happen by luck about one time in three. Thirty good runs happen by luck about one time in 25. Even better is a test that forces the bad moment every time.

### 2. What was the cause, in two sentences?

| Good answer | Bad answer |
|---|---|
| "The payment message sometimes arrives twice at the same moment. We checked for doubles, but both copies passed the check before either was saved." | "I added a retry and cleaned up the code." |

The bad answer says what was changed, not why the bug happened. If nobody knows the cause, the bug may only have become rarer, and then it comes back.

### 3. What else did you test?

| Good answer | Bad answer |
|---|---|
| "All 40 tests ran and passed, none were skipped. There is no test for refunds, so I tried a refund by hand." | "I only changed one line, so nothing else can break." |

One line can break something else. If the app has no other tests, that is no shame, but you should know it. Then ask what was tried by hand.

### 4. Since when is it live, and which old records are still wrong?

| Good answer | Bad answer |
|---|---|
| "Live since Tuesday 14:10. Seven older orders have a wrong total. Here is the list. I have changed nothing in them yet." | "It is merged." |

"Merged" means that the new code is in the project. It does not always mean that your customers use it. And a fix stops new cases; it does not repair old ones.

**Before anyone changes the records on that list,** ask for a backup. **Before you refund anyone on it,** [check both payments at your payment provider](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html): one may already be refunded or not completed, or there may be only one.

### 5. What did you not check?

| Good answer | Bad answer |
|---|---|
| "I did not test with your real payment provider, only with a copy of its messages. And I did not look at refunds." | "Everything is checked." |

Every fix has limits. Someone who can name them has looked for them.

## Copy this message to your developer

> Thank you for the fix. Before I close this, please send me:  
>
> 1. The result of one test that shows the bug: failing on the old code (before your fix), and the same test passing on the new code. If the bug only happened sometimes: how many runs, and how many failed?  
> 2. The cause, in two sentences.  
> 3. The result of all the other tests, or what you tried by hand.  
> 4. The date and time the fix went live, and a list of records that are still wrong. Please do not change them yet.  
> 5. What you did not check.  
>
> Screenshots are fine. Please leave out customer names and card details, also in the list. If you could not make the bug happen, tell me what you tried. That is a useful answer too.

## Check it yourself in ten minutes

You need the message above answered, your first bug report, and a test account. Do not use a real customer's account or card.

1. **Compare the two results (2 minutes).** Is it the same test name in both? Does the failure describe your problem? On the new code, look for "0 failures" and "0 skips" (the words differ per tool). A skipped test did not run.
2. **Check that it is live (1 minute).** Is the live date later than the last case you know? If a customer had the same problem after that time, it is not solved yet. Send the developer the order number and the time, without customer names or card details, and ask them to save the logs now.
3. **Repeat your first report (3 minutes).** Take the same steps, on the same kind of phone or computer, in the live app. If that would charge money, change real records or send something to a customer, ask for a test version instead.
4. **Look in a second place (1 minute).** Reload the page. Then look where the result really counts: the payment provider, the inbox, the export. A green "Saved" message is not proof.
5. **Try the neighbour (2 minutes).** Was the bug in paying? Then also try a discount code or a refund, in a test version. No test version? Ask the developer to show you.
6. **Put a date in your calendar (1 minute).** On that day, look for new cases in your own records, and for payments also at your payment provider. If the bug came about once a week, at random, one quiet week happens by luck more than one time in three. Three quiet weeks: about one time in 20. So wait about three times as long as the usual gap.

Step 3 going well is a good sign, not proof. If step 3 goes wrong, the problem is still there: send the developer the time, the steps and a screenshot without customer names or card details.

### If the developer could not make the bug happen

Then nobody can prove that it is fixed, and an honest developer says so. Do not close it. First ask them to save the logs of the cases you know, because some hosts delete them within days. Then ask for two things: a list of what was tried, and extra logging, so that the next case leaves a trace. Decide together how long you will wait for that next case.

## What to agree on before you pay

Do this before the work starts. A few lines in a message are enough to avoid most confusion:

- **What "done" means:** the five answers above, and your own check.
- **The price, and what you pay if the bug cannot be reproduced.**
- **If the same bug comes back:** who pays for a new try, and until when? Name the bug by what the customer sees, so that both of you mean the same thing.
- **Old wrong records:** is repairing them included? It is often separate work. Ask for a backup first.
- **Who puts the fix live,** and how it can be undone.
- **The test is part of the delivery.** It stays with your code, so that it can warn you later.

Be fair in return. A new wish is new work, not a bug that came back. And if you pay through a platform, look up how many days you have to check the work. The money may be released automatically if you do not answer in time.

### Copy this into your next job post

> Please deliver the fix together with an automated test that fails on the current code and passes, unchanged, on the new code. Show me both results and the result of the other tests, explain the cause in two sentences, and tell me what you did not check. Tell me when the fix is live and which existing records are already wrong. Test with made-up data, and ask me before opening real customer data. If you cannot reproduce the bug, tell me what you tried and what you need. In your offer, please say what I pay in that case, and what happens if the same bug comes back.

## If the developer says no

First find out why. The reason decides what you do:

- **"That takes extra time."** This can be fair, if a test was never part of the price. Ask what it costs for this one bug only. For a bug that has come back twice, I would pay it.
- **"This app has no tests."** Then ask for the same proof by hand: a short screen recording of the bug on the old version, and of the same steps on the new version, both on a test copy and not in the live app.
- **"This bug cannot be tested."** Sometimes true, often only hard. Ask what makes it hard, and what would show you that the bug is back.
- **"You have to trust me."** Say: "I do. I also have to explain this to my customers, so I need the cause and the two results."

Still no? Stay calm and keep it in writing. Say that you see the bug as open, and what is missing. Do not add new conditions to work you already agreed to pay for; use them for the next job. Make sure that you, not only the developer, can get into the code, the hosting and the domain name. Then ask a second developer for one small thing: a test that shows whether the bug is still there.

## What the proof looks like: an example

I built this small shop app to show the method. It is not a client's system. A customer pays 50.00 once, and the order shows 100.00 paid.

**The failing test.** It sends the same payment message twice at the same moment. Then it looks at the order. This is the result on the old code and on the new code (amounts in cents, shortened):

```
Before   order was credited twice.
         Expected: 5000
           Actual: 10000
         35 runs, 1 failure, 0 skips

After    35 runs, 0 failures, 0 skips
```

You can read this without knowing the language. The order should say 50.00 and it says 100.00: that is the customer's problem, in numbers. After the fix, the same 35 tests ran, and none failed. Both versions were run three times on 25 December 2026, with the same result each time.

**The fix.** The old code asked "have I seen this payment message before?" and then wrote it down. Two copies could both hear "no". Now the database itself refuses a second copy of the same message.

**The note.** It gives the cause in a few lines, how to find and correct orders that already have a wrong total, in which order to put the fix live, and what is left out. For example, the app does not check who sent the payment message. A real app must.

### 34 tests did not notice the bug

Look at the first result again: 35 tests ran on the old code, and only one failed. Several of the 34 others also send the same payment twice, but one *after* the other. The old code handles that well, so these tests pass, with the bug still there.

A developer could have shown you one of those tests and said, honestly, "I tested double payments, and it works." That is why you ask for the result on the old code too. The question behind it is: **could this test pass while my customer still has the problem?**

Your developer can run the example: [the code, the failing test, the fix and the note](https://github.com/HungGithubUser/rails-payment-webhook-bugfix). There is also [a .NET example](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html), for technical readers.

## What even a good test does not tell you

- **It covers one cause.** The same complaint can have a second cause. That is why you still look for new cases on the date in your calendar.
- **It usually runs on the developer's computer,** not in your live app.
- **It does not repair the past.** Refunds, wrong totals and missing orders need their own list. Were customers charged twice? [Start with these steps](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html). Did they pay without getting an order? [Check this](https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html#check-the-money) before you refund or add anything by hand.

This page is practical advice, not legal advice. For a dispute about payment, read your contract and the rules of the platform, or ask a lawyer.

* * *

**Next step, if the bug is still there:** I find and fix one bug in .NET, Ruby on Rails, Node.js/TypeScript or PostgreSQL, and you get the failing test, the fix and the note. It costs $60 if you can make the bug happen every time, $150 if it only happens sometimes, and $300 if it crosses two services. I do not put the fix live, so you also need someone who can. If I cannot reproduce it, I tell you what I tried, cancel the order, and you get my full price back; Upwork may keep its own client fee.

[See how the bug fix works](https://hunggithubuser.github.io/reliable-backend/bugfix.html)

Written with AI tools.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
