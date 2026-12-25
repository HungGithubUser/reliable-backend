# Customers charged twice? What to do today, step by step

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html
- Summary: Is it a real double charge or a hold? How to stop it, find everyone who was hit, refund, tell customers, and what to send a developer.

Duong Quang Hung · 23 December 2026 · updated 25 December 2026

**Do not refund yet. First open your payment provider** (Stripe, PayPal, Shopify Payments) and find this customer's payments. A bank app is not enough: it can show two lines for one payment. You will see one of three things:

![Three cases, by what the payment provider shows for one order. One: two completed payments. The customer was charged twice; refund one today. Two: one completed payment and one only on hold. Not charged twice; do not refund. If you can, cancel the hold; if not, the bank releases it. Three: one completed payment, but your own app shows two. Counted twice; no refund, correct the order.](https://hunggithubuser.github.io/reliable-backend/blog/img/charged-twice-three-cases.svg)

What your payment provider shows decides what you do.

Steps 1 to 5 are for you, today; the part after that is for finding the cause. New cases coming in right now? Do [step 3](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html#step-3-stop-it) first. Only emails are doubled? If a scheduled job sends them, pause it, then go to [the cause](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html#get-the-cause-fixed).

## 1. Check that it is really two payments

Answer the customer first, so that they do not go to their bank: "Thank you for telling us. We are checking your payments now and will write again today."

- **Two completed payments for one order.** The customer paid twice. In Stripe, both say ["Succeeded"](https://docs.stripe.com/payments/payment-intents/verifying-status).
- **One completed, one on hold.** A hold is money the bank has set aside but not paid to you. In Stripe it says "Uncaptured". If you can still see the hold there, cancel it, so that it cannot become a second payment. Do not refund the real payment. Are both on hold? Collect only one, and cancel the other.
- **One completed, and the second is only in the customer's bank app.** That is probably also a hold. It can stay visible [up to 30 days, says Shopify](https://help.shopify.com/en/manual/payments/payment-authorization), depending on the bank.
- **One completed payment, but your app shows two** payments, two orders or double credit. The customer's money is fine; your records are wrong. Refund nothing. Correct the order or the balance, and write down what you changed.

Two more checks. Did the customer pay once by card and once by PayPal? Look in both. Are there two different orders? Then ask the customer: some people do buy the same thing twice.

## 2. Refund the extra payment

Refund one of the two payments in full, today. Keep the one that your app or shop shows with the order, and refund the other. Afterwards, check that the order is still paid in your app. Do not wait for the cause. But go through this list first:

- **Is one already refunded?** Look at both payments. If so, do not refund again. Is the refund "pending"? Wait, and do not pay the customer another way. In Stripe, a card refund [waits when your balance is too low](https://docs.stripe.com/refunds): add money to the balance. Does it say "failed" or "canceled"? Then the customer did not get the money; ask your payment provider how to pay it back.
- **Is there a dispute?** If the customer already went to the bank or opened a PayPal case, go to [the dispute part](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html#if-the-customer-went-to-the-bank) below.
- **Was it paid from a bank account, not a card** (for example SEPA direct debit)? Ask your payment company first. The customer's bank can also return the money, and then [you may pay it back twice](https://docs.stripe.com/refunds).
- **Is it a subscription?** Look for a second active subscription. If there is one, refund its payment and cancel it, so that it does not charge again. Keep the other one. Refund only once: Stripe [can also refund while you cancel](https://docs.stripe.com/billing/subscriptions/cancel).
- **Is it a shop?** Two orders: refund the one that you will not send, and stop its parcel. One order with two payments: refund only the money, not the items; if you cannot, ask the support of your shop system first. In Shopify, an item that you refund before it is sent [can no longer be sent](https://help.shopify.com/en/manual/fulfillment/managing-orders/refunding-orders). Then check that the order you do send is still open.
- **WooCommerce?** A "manual" refund, or the status "Refunded", [sends no money](https://woocommerce.com/document/woocommerce-refunds/). Check in your payment provider that the refund is there.

The fee on the extra payment is not returned by [Stripe](https://docs.stripe.com/refunds), [PayPal](https://www.paypal.com/us/cshelp/article/how-do-i-issue-a-refund-help101) (US page) or [Shopify Payments](https://help.shopify.com/en/manual/fulfillment/managing-orders/refunding-orders). PayPal takes refunds up to 180 days after the payment.

### If the customer already went to the bank

The bank can take the money back from you. This is called a dispute or chargeback, and it usually costs a fee.

- **Do not refund the other payment as well,** or the customer may get both back.
- **It was a real double charge, not refunded yet:** accept the dispute. [Shopify says you have to](https://help.shopify.com/en/manual/payments/chargebacks/chargeback-reasons). In Stripe you [cannot undo this](https://docs.stripe.com/disputes/responding), so check that it is the extra payment.
- **It says "inquiry", not dispute:** the bank is only asking. A full refund of that payment [may settle it](https://docs.stripe.com/disputes/how-disputes-work), often without the fee. Answer the inquiry too.
- **You had already refunded it, or they were two real orders:** [send the proof](https://help.shopify.com/en/manual/payments/chargebacks/chargeback-process): the refund, or both receipts.
- **Watch the deadline.** With Stripe and Shopify it is [usually 7 to 21 days](https://docs.stripe.com/disputes/responding); the exact date is in the dispute. With Stripe, no answer means you lose.
- **PayPal:** answer inside the case. For a claim or a chargeback you have [10 days](https://www.paypal.com/us/security/disputes-chargebacks) (US page); if you do not answer a claim, the customer wins. Was it a real double charge, not refunded yet? If the case is still a "dispute", refund it [inside the case](https://www.paypal.com/us/cshelp/article/how-do-i-issue-a-refund-in-a-dispute-help342): a full refund closes it. For a claim or a chargeback, ask PayPal how, before the deadline. Do not send a separate refund without asking PayPal.

## 3. Stop it from growing

- **Charges made by a scheduled job** (renewals, invoices): pause that job.
- **It started after a release or a new plugin:** ask your developer if you can safely go back to the version before it.
- **New duplicates every hour at checkout:** turn off that payment method, or the checkout, until it is fixed. If it is rare, keep selling and check every day.
- **Do not turn off the payment messages (webhooks) yourself.** Your app may then miss real payments.
- **Tell your team:** nobody asks a customer to "just try again" before looking in the payment provider.
- **Keep the evidence.** Ask your developer to save the logs today, because many systems delete them after some days. Do not delete the double orders.

## 4. Find everyone who was hit

1. Export the completed payments from your payment provider to a spreadsheet. Start a few days before the first case you know.
2. Put the customer's email in column A and the amount in column B. In an empty column, type `=COUNTIFS(A:A,A2,B:B,B2)` in row 2 and copy it down. (Some language settings need `;` instead of `,`.)
3. Look at every row with 2 or more. Two payments a month apart are probably a normal renewal. Rows without an email can show 0, also when they are double: check those by hand.
4. Do steps 1 and 2 for each suspect.

This misses customers who used two email addresses, and orders that only your app counted twice. Your developer can search for those later.

Keep one list: customer, order, both payment IDs, both times, refund ID, date you wrote to them. It also prevents a second refund.

## 5. Tell the customers who were hit

Refund first, then write. Write to everyone on your list, also those who have not complained.

> **We charged you twice; the extra payment is refunded**  
>
> Hello [name],  
> On [date] we charged you twice for order [number]. That was our mistake, and we are sorry.  
> We refunded the extra [amount] on [date]. It can take [5 to 10 business days] before you see it. The extra charge may also just disappear from your statement.  
> You do not need to do anything. [Your order arrives as planned.] If you do not see the money by [date], reply to this email.

The 5 to 10 business days are [Stripe's estimate](https://docs.stripe.com/refunds). A PayPal refund to a card [can take a month or longer](https://www.paypal.com/us/cshelp/article/where-is-my-refund-help130).

For a hold, a shorter answer:

> We checked: we received one payment of [amount]. The second line looks like a hold by your bank, not a payment to us. Your bank can tell you when it goes away. If it does become a completed payment, send us a screenshot without your card number and we will look again.

## Then get the cause fixed

If you do not, it can happen again. **Shop on Shopify or WooCommerce?** Ask the support of the platform or the payment plugin first; it may be a known problem. WooCommerce has [a checklist for double orders](https://woocommerce.com/document/managing-orders/troubleshooting-orders/).

The rest of this page is for an app that was built for you. No developer? [I fix bugs like this for a fixed price](https://hunggithubuser.github.io/reliable-backend/bugfix.html).

## The likely causes

Usually the system did the same work twice, and nothing noticed. That is why the log may show no error. The time between the two payments is a hint, not proof:

- **Less than a second or two:** a double click, or the same message arriving twice. A payment provider tells your app "this was paid" with a message (a webhook), and [Stripe says the same one may arrive more than once](https://docs.stripe.com/webhooks#handle-duplicate-events).
- **Seconds to minutes, after an error or a slow page:** a retry, by the software or by the customer. The first try had worked after all.
- **Right after a release or restart, or many customers at the same hour:** a job that ran twice.

### The cure: make the action safe to repeat

Every order gets one unique key (an "idempotency key"), made before the customer can click "Pay". For a renewal, make it from the subscription and the period, so that a second run of the job gets the same key. Each retry or second click carries the same key, so your system and the payment provider can refuse the second one. After a timeout, keep the old key: the first try may have worked. Use a new key only when the provider clearly refused the first try, for example a declined card; with the old key, [Stripe can repeat the old error](https://docs.stripe.com/error-low-level). With Stripe, use the same PaymentIntent for the second card. After a day, look in the provider before you try again: the old key may be gone. [Stripe](https://docs.stripe.com/api/idempotent_requests) and [PayPal](https://developer.paypal.com/api/rest/reference/idempotency/) support this; not every PayPal call does. Payment messages need the same: the database refuses a message ID it already has. Save that ID in the same transaction as the change to the order; otherwise a crash between the two loses the payment. Stripe can also send two messages with different IDs for one payment, so compare the payment ID and the message type too. Only blocking the button after one click does not stop retries or double messages.

## What to send a developer

For three to five cases, collect:

- the order number and both payment IDs;
- both times, to the second, with the time zone;
- which of the three cases in the picture it is;
- what the customer saw: an error, a slow page, did they click again?
- what changed around the first case: a release, a new plugin, a restart, an outage.

Leave out customer names, card details and passwords. Then copy this:

> Some payments are [charged / counted] twice. I have [number] cases with payment IDs and exact times.  
> 1. Please find the cause, and show it with an automated test that fails on the code we have now and passes after the fix.  
> 2. Tell me what happens if the customer clicks twice, if a call to the payment provider is retried, and if the same payment message arrives twice at the same moment.  
> 3. Tell me how to find the duplicates we already have, and what the fix does not prevent.  
> 4. What do I pay if you cannot find the cause?

## An example you can run

I built this small shop app to show the method; it is not a client's system. A customer pays 50.00 once, and the order shows 100.00 paid. The payment message arrived twice at the same moment. The app did check for doubles, but both copies were checked before either was saved. The same 35 tests, before and after the fix (amounts in cents):

```
Before   order was credited twice.
         Expected: 5000
           Actual: 10000
         35 runs, 1 failure

After    35 runs, 0 failures
```

Your developer can run it: [the code, the failing test, the fix, and how to correct the wrong totals](https://github.com/HungGithubUser/rails-payment-webhook-bugfix). Also for your developer: the [crash map](https://hunggithubuser.github.io/reliable-backend/blog/crash-map.html) shows where a restart leads to a second charge, and in another test automatic retries turned [one call into four orders](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html).

## What this page cannot tell you

This is not legal or tax advice. Rules on refunds, on telling customers and on correcting invoices differ per country; ask your accountant or a lawyer. The facts about payment companies come from the linked pages, read on 25 December 2026. If your own account says something else, or you are not sure, ask your payment company.

* * *

**Next step, if you have no developer for this:** I find and fix one bug like this in .NET, Ruby on Rails, Node.js or PostgreSQL. It costs $60 if you can make it happen every time, $150 if it only happens sometimes, and $300 if it crosses two services. A double charge through a payment company costs $150 when only your own code has to change. You order and pay on Upwork, a website for hiring freelancers, so you need an account there. If I cannot reproduce it, you get my full price back; Upwork may keep its own client fee. The price is for the fix: I do not refund past charges, and I do not put the fix live, so you also need someone who can.

[See how the bug fix works](https://hunggithubuser.github.io/reliable-backend/bugfix.html)

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
