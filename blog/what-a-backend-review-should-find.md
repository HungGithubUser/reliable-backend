# Paying for a backend review? Check these five things first

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/what-a-backend-review-should-find.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/what-a-backend-review-should-find.html
- Summary: Fixed-price code audit offers look alike. Five things to check in a sample report before you pay, with examples from a public review of Microsoft's eShop.

Duong Quang Hung · 23 December 2026

Fixed-price code audits are advertised from about $200 to $2,000 and more. The offers look alike: "expert review, detailed report". What you want to know is whether you'll be able to act on the result.

Ask for a sample report and check these five things. My examples come from a review I did of eShop, Microsoft's reference shop application. It is a demo, and its authors flag some of these gaps themselves.

![Checklist: five things a review report should show. 1, what happens to the business. 2, proof: a test or the steps that lead to the problem. 3, what was fine. 4, a fix list your team can start on: place in the code, smallest fix, estimate. 5, what it does not cover. Example of proof from my review of eShop, a demo application: a test starts with 10 items in stock and delivers the same order of 2 twice; the stock should be 8 and ends at 6.](https://hunggithubuser.github.io/reliable-backend/blog/img/five-things-in-a-review-report.svg)

The five checks in this article. The example is from my review of eShop, a demo application.

## 1. Does each finding say what happens to the business?

Weak: "Message acknowledgement is not handled correctly."

Useful: "If the database times out at the wrong moment, a paid order stays stuck and the stock is never reduced. One line in a log is the only trace."

With the second one you can decide how urgent it is.

## 2. Is there proof?

Anyone can write "this may cause duplicates". In the eShop review, a test starts with 10 items in stock and delivers the same order of 2 twice. The stock should be 8. It ends at 6.

Some risks can't be shown with a simple test. The report should say which ones, and describe the steps that lead to the problem.

## 3. Does it say what was fine?

A list of problems doesn't tell you what was looked at. In the eShop review I suspected that one kind of message would crash the part of the application that receives messages. A test showed it doesn't, so I dropped the finding and wrote that down.

## 4. Can your team start on Monday?

Each finding needs the place in the code, the smallest fix and an estimate. "Consider a redesign" is not a fix list.

## 5. What does it not cover?

Mine covers how a service handles its messages, the notes that parts of a system send each other, such as "order paid". They can get lost, doubled, stuck or out of order. It doesn't cover security or load testing. If an offer covers everything, ask how deep it goes.

## Before you pay, ask

- May I see a complete sample report?
- Which findings will come with a test or a step-by-step scenario?
- What is not included?
- Who reads my code, and are AI tools used?

## My own answers

The [full eShop report and its ten tests](https://github.com/HungGithubUser/eshop-reliability-review) are public. Seven of the ten fail, and they prove the four findings. A review of one .NET service [costs €450 and takes a week](https://hunggithubuser.github.io/reliable-backend/review.html). Serious findings come with a test or a scenario. I read the code myself and use AI tools on it only if you say yes first. If nothing in the report is worth acting on, you don't pay.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
