# One backend bug fixed, with a test that proves it

Markdown version of https://hunggithubuser.github.io/reliable-backend/bugfix.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/bugfix.html
- Summary: Customers charged twice, orders that disappear, errors that only happen sometimes. One bug in a .NET, Ruby on Rails or Node.js app, or its PostgreSQL database, for a fixed price from $60. Not reproduced: my full price back.

Customers charged twice, orders that disappear, an error that only happens sometimes. Tell me what you see; you do not need to know the cause. Fixed price, from $60. If I cannot reproduce the bug, you get my full price back; Upwork may keep its own client fee.

[Describe your bug](mailto:hungduong150698@gmail.com?subject=One%20bug&body=Hi%20Hung%2C%0A%0AWhat%20goes%20wrong%3A%20%0AWhat%20we%20expected%20instead%3A%20%0AEvery%20time%20or%20only%20sometimes%3A%20%0AWhat%20the%20app%20is%20built%20with%2C%20if%20you%20know%3A%20%0A) [See the prices](https://hunggithubuser.github.io/reliable-backend/bugfix.html#pricing)

I take apps built with .NET (C#), Ruby on Rails or Node.js/TypeScript. Not sure what yours is? Ask. Write to hungduong150698@gmail.com: what goes wrong, and what you expected instead. I reply within one working day, and I tell you if I cannot help. Please leave out customer names and card details. The order and the payment go through Upwork, so you need an Upwork account to order. Did we meet on Upwork? Then please keep writing to me there.

**Are customers being charged twice now?** Do not wait for me: [do these steps today](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html). My fix does not refund past charges.

![Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/hung.jpg)

**I do the work myself.** Duong Quang Hung, .NET backend engineer in Ho Chi Minh City, formerly a backend lead at Thoughtworks. There I designed and built a system that checks refund requests for fraud. At Ascenda I built a car booking and cancellation flow in Ruby on Rails, with a design that makes each transaction traceable, because refunds settle later. [More about me](https://hunggithubuser.github.io/reliable-backend/en.html)

## What it costs

### Every time · $60

You can make the bug happen whenever you want. 3 days.

### Only sometimes · $150

It comes and goes, for example when two people click at the same moment. 10 days, or 5 if I may use AI tools.

### Two services · $300

The bug crosses two services, or a queue and a database. 7 days.

If a $60 bug turns out to be the $150 size, I stop and tell you. You then choose: a new order for $150, or no order. Either way I cancel the first one and you get my full price for it back; Upwork may keep its own client fee.

A double charge through a payment company costs $150 when only your own code has to change. Not sure which one fits? [Ask me](mailto:hungduong150698@gmail.com?subject=Which%20bug%20price%20fits) before you order. The days start when you have ordered and sent me the code and the answers Upwork asks for. Upwork adds its own client fee to these prices.

## What you get

- **A test that fails because of the bug** and passes after the fix. You keep it. Run it with your other tests and you see it if the bug comes back.
- **A free second fix if the same bug comes back** within 30 days after I deliver, from the same cause, in code nobody else has changed.
- **The fix,** as changed code.
- **A short note:** the cause, the result of your other tests if they can be run, and what I did not check.

## An example you can run

A customer pays 50.00 once, and the order shows 100.00 paid. It happens rarely, and never on a developer's computer. The payment company sent its message twice at the same moment, and the app counted it twice. The same 35 tests, before and after the fix (amounts in cents):

```
Before   order was credited twice.
         Expected: 5000
           Actual: 10000
         35 runs, 1 failure

After    35 runs, 0 failures
```

I built this example to show the method. It is not client work, and AI tools helped write it. [The code, the failing test and the fix](https://github.com/HungGithubUser/rails-payment-webhook-bugfix) · [Why to ask for the test that failed before](https://hunggithubuser.github.io/reliable-backend/blog/is-the-bug-really-fixed.html)

Two more examples, made the same way: [a .NET page that got slower every month](https://github.com/HungGithubUser/dotnet-slow-page-bugfix) (2.6 seconds before, 0.4 after, one line changed) and [a TypeScript sales report that missed its last day](https://github.com/HungGithubUser/node-missing-last-day-bugfix) (10 of 12 months too low before, none after).

## How it goes

1. **You describe the problem** first, without code. If I can take it, I tell you which price fits, and you order and pay on Upwork. With the order you send a ZIP file of the code, or a cut-down version that shows the bug, with passwords and keys removed. After I deliver, you have 14 days to approve the work or ask for changes; then Upwork pays me. I never need production data.
2. **I reproduce it in a test.** If I cannot, I tell you what I tried and cancel the order. You get my full price back; Upwork may keep its own client fee.
3. **I fix it** and run your other tests too, if they can be run. If I can reproduce the bug but not fix it, I also cancel the order: you get my full price back in the same way, and you keep the failing test.
4. **You get the test, the fix and the note.** I do not put the fix live, so you need someone who can.

## When this is not the right offer

- **Messages get lost or doubled and nobody knows where.** Start with a [one-week review of one .NET service](https://hunggithubuser.github.io/reliable-backend/review.html): €450 fixed, no useful findings, no fee.
- **You need new features, front-end work or someone to work on your live system.** Those are not included. For more .NET backend work than one bug, see [part-time help at €40/hour](https://hunggithubuser.github.io/reliable-backend/en.html).
- **Your app is built with something else.** I take .NET (C#), Ruby on Rails, Node.js/TypeScript and PostgreSQL, but not the old .NET Framework 4.x. If you do not know what yours is, ask.
- **It is a healthcare system.** I do not take those.

## Questions

**Do you use AI tools?**

Only if you say yes first. With AI tools, parts of your code are sent to the tool's provider, which may keep them under its own terms. So I ask before we start. If you say no, or say nothing, I work without them.

**Will you sign an NDA?**

Yes. I delete my copy of your code after the work.

**My developer has left. Can I still order?**

Yes, if you can get to the code. Tell me where it is kept (for example GitHub), and I will explain how to send me a copy. I do not put the fix live, so you also need someone who can.

**What can I check before I order?**

The example above, which you can run yourself, and a [review of Microsoft's eShop demo](https://github.com/HungGithubUser/eshop-reliability-review) with tests for each problem. For TypeScript, there is [a small service with tests](https://github.com/HungGithubUser/shop-order-sample) that turns each paid Shopify order into one print job, or sends the shop owner a message. It is my own sample, made with AI tools, not client work, and it was never run against Shopify or a real printing company.

[Describe your bug](mailto:hungduong150698@gmail.com?subject=One%20bug&body=Hi%20Hung%2C%0A%0AWhat%20goes%20wrong%3A%20%0AWhat%20we%20expected%20instead%3A%20%0AEvery%20time%20or%20only%20sometimes%3A%20%0AWhat%20the%20app%20is%20built%20with%2C%20if%20you%20know%3A%20%0A) [Order on Upwork](https://www.upwork.com/services/product/2135322254013032113)
