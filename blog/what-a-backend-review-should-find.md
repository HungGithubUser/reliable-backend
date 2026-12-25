# Paying for a backend review? Check these five things first

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/what-a-backend-review-should-find.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/what-a-backend-review-should-find.html
- Summary: Fixed-price code audit offers look alike. Five things to check in a sample report before you pay, with examples from a public review of Microsoft's eShop.

Duong Quang Hung · 23 December 2026

A backend is the part of your app that users don't see. Fixed-price audits of its code are advertised from about $200 to $2,000 and more. The offers look alike: "expert review, detailed report". What you want to know is whether you'll be able to act on the result.

**Ask for a complete sample report before you pay, and check five things in it:** what each problem does to the business, proof, what was fine, a fix list your team can start on, and what it does not cover.

If you already know which bug hurts you, you may not need a review. Ask for that bug to be fixed, [with a test that failed before](https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html). I do that too, [from $60 for one bug](https://hunggithubuser.github.io/reliable-backend/bugfix.html).

My examples come from a review I did of eShop, Microsoft's reference shop application. It is my own project, made with AI tools; Microsoft did not order it. eShop is a demo, and its authors themselves flag one of the gaps I found.

![Checklist: five things a review report should show. 1, what happens to the business. 2, proof: a test or the steps that lead to the problem. 3, what was fine. 4, a fix list your team can start on: place in the code, smallest fix, estimate. 5, what it does not cover. Example of proof from my review of eShop, a demo application: a test starts with 10 items in stock and delivers the same order of 2 twice; the stock should be 8 and ends at 6.](https://hunggithubuser.github.io/reliable-backend/blog/img/five-things-in-a-review-report.svg)

The five checks in this article. The example is from my review of eShop, a demo application.

## 1. Does each finding say what happens to the business?

Weak: "Message acknowledgement is not handled correctly."

Useful: "If the database times out at the wrong moment, a paid order stays stuck and the stock is never reduced. One line in a log is the only trace."

With the second one you can decide how urgent it is.

## 2. Is there proof?

Anyone can write "this may cause duplicates". In the eShop review, a test starts with 10 items in stock and delivers the same order of 2 twice. The stock should be 8. It ends at 6. In a review, a failing test like this one is the proof: it shows the problem happening.

Some risks can't be shown with a simple test. The report should say which ones, and describe the steps that lead to the problem.

## 3. Does it say what was fine?

A list of problems doesn't tell you what was looked at. In the eShop review I suspected that one kind of message would crash the part of the application that receives messages. A test showed it doesn't, so I dropped the finding and wrote that down.

## 4. Can your team start on Monday?

Each finding needs the place in the code, the smallest fix and an estimate. "Consider a redesign" is not a fix list.

## 5. What does it not cover?

Mine covers how a service handles its messages, the notes that parts of a system send each other, such as "order paid". They can get lost, doubled, stuck or out of order. It doesn't cover security or load testing. If your worry is hackers, you need a different review. If it is slow database queries, see [my PostgreSQL page](https://hunggithubuser.github.io/reliable-backend/postgresql.html). If an offer covers everything, ask how deep it goes.

## Before you pay, ask

- **May I see a complete sample report?** A table of contents is not enough. If the sample shows another client's name or code without permission, yours may be next.
- **Which findings will come with a test or a step-by-step scenario?** It should be at least the serious ones.
- **What is not included?** A good answer names things.
- **Who reads my code, and are AI tools used?** With most AI tools, parts of your code are sent to another company. You should be asked first.
- **When do I pay, and what if the report has nothing useful?** Get the answer in writing.

## Before you share your code

- **Give access to read, not to change**, and end it when the review is done. A [personal GitHub account](https://docs.github.com/en/repositories/managing-your-repositorys-settings-and-features/repository-access-and-collaboration/permission-levels-for-a-personal-account-repository) can't do that for private code: send a copy without its history instead.
- **Share no passwords and no customer data.** A code review doesn't need them.
- **Was a password ever saved in the code? Have your developer change it first, in the app too.** Deleting it is not enough, because the code's history can still show it. [GitHub gives the same advice](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/removing-sensitive-data-from-a-repository).

Keep the finished report private too: it lists your weak spots.

## My own answers

The [full eShop report and its ten tests](https://github.com/HungGithubUser/eshop-reliability-review) are public. Seven of the ten fail on purpose: they prove the four findings. A review of one .NET service [costs €450 and takes a week](https://hunggithubuser.github.io/reliable-backend/review.html), or two weeks if you do not want AI tools used on your code. Serious findings come with a test or a scenario. I read the code myself and use AI tools on it only if you say yes first. You are invoiced after delivery. If nothing in the report is worth acting on, you don't pay.

Not a developer? Start with [this second sample report](https://hunggithubuser.github.io/reliable-backend/sample-review.html), a review of my own open-source service: its first section is written for whoever decides. Not sure a review is what you need? [Email me what worries you](mailto:hungduong150698@gmail.com?subject=Do%20I%20need%20a%20review%3F&body=Hi%20Hung%2C%0A%0AWhat%20worries%20me%20about%20our%20app%3A%20%0AWhat%20it%20is%20built%20with%2C%20if%20you%20know%3A%20%0A) (hungduong150698@gmail.com). I reply within one working day.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
