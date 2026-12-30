# Slow page, double charge, missing order? I fix one bug for a fixed price

Markdown version of https://hunggithubuser.github.io/reliable-backend/bugfix.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/bugfix.html
- Summary: A page that gets slower, customers charged twice, orders that disappear. One bug in a .NET, Ruby on Rails or Node.js app, or its PostgreSQL database, for a fixed price from $60. Not reproduced: my full price back.

Tell me what you see; you do not need to know the cause. Fixed price, from $60. If I cannot reproduce the bug, you get my full price back; Upwork may keep its own client fee.

[Describe your bug](mailto:hungduong150698@gmail.com?subject=One%20bug&body=Hi%20Hung%2C%0A%0AWhat%20goes%20wrong%3A%20%0AWhat%20we%20expected%20instead%3A%20%0AEvery%20time%20or%20only%20sometimes%3A%20%0AWhat%20the%20app%20is%20built%20with%2C%20if%20you%20know%3A%20%0A)

The button opens an email to hungduong150698@gmail.com. Asking is free. I reply within one working day, and I tell you if I cannot help. Please leave out customer names and card details. I take apps built with .NET (C#), Ruby on Rails or Node.js/TypeScript. Not sure what yours is? Ask.

**Does an agency or a developer look after your app?** Send them this page and ask: "What is our app built with? Can you fix this, or send the code and put the fix live?" I do not put it live myself. **Nobody left who can?** Then do not order yet: write to me first.

**Are customers being charged twice now?** Do not wait for me: [do these steps today](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html). My fix does not refund past charges.

## What do you see, and what does it cost?

### Every time · $60

**A page is always slow, or a report is always wrong.** You can make the bug happen whenever you want. 3 days.

### Only sometimes · $150

**Some customers are charged twice, or a booking is added twice.** It comes and goes, for example when two people click at the same moment. 10 days, or 5 if I may use AI tools.

### Two services · $300

**An order is paid in one system and missing in the other.** The bug crosses two services, or a queue and a database. 14 days, or 7 if I may use AI tools.

For a slow page, we first agree what "fast enough" means. A double charge through a payment company costs $150 when only your own code has to change. Not sure which one fits? Ask before you order. Upwork adds its own client fee to these prices.

If a $60 bug turns out to be the $150 size, I stop and tell you. You then choose: a new order for $150, or no order. Either way I cancel the first one and you get my full price for it back; Upwork may keep its own client fee.

## An example: before and after

![Opening one slow page took 2.6 seconds before the fix and 0.4 seconds after it. One line changed. The numbers stayed the same. My own example with 8 years of invented invoices on a test computer, 26 December 2026, made with AI tools, not client work.](https://hunggithubuser.github.io/reliable-backend/blog/img/slow-page-before-after.svg)

The page loaded every invoice ever made to show the few that were not paid. These are my own examples, made with AI tools, not client work. Each has the code, the test that failed before the fix, and the fix:

- [The slow page in the picture](https://github.com/HungGithubUser/dotnet-slow-page-bugfix) (.NET)
- [One payment that was sometimes counted twice](https://github.com/HungGithubUser/rails-payment-webhook-bugfix) (Ruby on Rails)
- [A gift card that was sometimes added twice](https://github.com/HungGithubUser/node-added-twice-bugfix) (Node.js/TypeScript and PostgreSQL)
- [A sales report that missed its last day](https://github.com/HungGithubUser/node-missing-last-day-bugfix) (Node.js/TypeScript and PostgreSQL)

![Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/hung.jpg)

**I do the work myself.** Duong Quang Hung, .NET backend engineer in Ho Chi Minh City, formerly a backend lead at an international software consultancy. There I designed and built a system that checks refund requests for fraud. At a travel and loyalty platform I built a car booking and cancellation flow in Ruby on Rails. [More about me](https://hunggithubuser.github.io/reliable-backend/en.html)

## What happens after you click

1. **You write what goes wrong,** without code. I answer with the price that fits, or that I cannot help.
2. **You order and pay on Upwork,** so you need an account there. Then you, your developer or your agency send me a ZIP file of the code, with passwords and keys removed; I explain how. I never need data from your live system. The days start when I have the order, the code and the answers Upwork asks for.
3. **I make the bug happen in a test, then fix it.** You get the test, the fix and a note, and your developer or agency puts the fix live. You have 14 days to approve the work or ask for changes; then Upwork pays me.

**If it does not work out:** if I cannot reproduce the bug, I tell you what I tried and cancel the order. You get my full price back; Upwork may keep its own client fee. If I can reproduce the bug but not fix it, I also cancel: you get my full price back in the same way, and you keep the failing test.

## What you get

- **The fix,** as changed code.
- **A test that fails because of the bug** and passes after the fix. You keep it. Run it with your other tests and you see it if the bug comes back.
- **A short note:** the cause, the result of your other tests if they can be run, and what I did not check.
- **A free second fix if the same bug comes back** within 30 days after I deliver, from the same cause, in code nobody else has changed.

## When this is not the right offer

- **Your app is built with something else.** I take .NET (C#), Ruby on Rails, Node.js/TypeScript and PostgreSQL, but not the old .NET Framework 4.x. If you do not know what yours is, ask.
- **Messages get lost or doubled and nobody knows where.** Start with a [one-week review of one .NET service](https://hunggithubuser.github.io/reliable-backend/review.html): €450 fixed, no useful findings, no fee.
- **You need new features, front-end work or someone to work on your live system.** Those are not included. For more .NET backend work than one bug, see [part-time help at €40/hour](https://hunggithubuser.github.io/reliable-backend/en.html).
- **It is a healthcare system.** I do not take those.

## Questions

**Do you use AI tools?**

Only if you say yes first. With AI tools, parts of your code are sent to the tool's provider, which may keep them under its own terms. So I ask before we start. If you say no, or say nothing, I work without them.

**Will you sign an NDA?**

Yes. I delete my copy of your code after the work.

**My developer has left. Can I still order?**

Yes, if you can get to the code. Tell me where it is kept (for example GitHub), and I will explain how to send me a copy. I do not put the fix live, so you also need someone who can.

**What else can I check before I order?**

[Why to ask for the test that failed before](https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html), and a [review of Microsoft's eShop demo](https://github.com/HungGithubUser/eshop-reliability-review) with tests for each problem.

[Describe your bug](mailto:hungduong150698@gmail.com?subject=One%20bug&body=Hi%20Hung%2C%0A%0AWhat%20goes%20wrong%3A%20%0AWhat%20we%20expected%20instead%3A%20%0AEvery%20time%20or%20only%20sometimes%3A%20%0AWhat%20the%20app%20is%20built%20with%2C%20if%20you%20know%3A%20%0A)

Did we meet on Upwork? Then please keep writing to me there. Have we agreed on the price? [Order on Upwork](https://www.upwork.com/services/product/2135322254013032113).
