# App down because everyone came at once? What to do in the next hour

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Updated: 2026-12-26
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html
- Summary: It fails at a launch, sale or class start. What to do now, how to see from your phone where it breaks, what to tell customers and what to ask a developer.

Duong Quang Hung · 23 December 2026 · updated 26 December 2026

**Failing right now?** Stop sending people to it, call the person who can get into the system, and check whether customers paid without getting an order.

Already over? First ask your developer or host to save the logs now. Then check [the money](https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html#check-the-money), and [find where it broke](https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html#see-where-it-breaks).

## 1. The next hour

1. **Stop the stream of new people.** Pause ads, emails, push messages and posts that send people to the app.
2. **Call your developer or your host's support.** Send them [this message](https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html#copy-this-into-your-job-post-or-message). Ask them to save the logs (the app's diary of errors) now, before anything else: some hosts delete them within days, or sooner when the app is busy. [Heroku, for example](https://devcenter.heroku.com/articles/logging), keeps at most 1,500 lines for a week, and on its newer platform none. A restart can erase them too, and break off running payments.
3. **Look at the newest payments.** Compare the last few payments at your provider (Stripe, PayPal) with the orders in your app. Do people pay and get nothing?
4. **Decide: keep selling or stop.**
   - **Slow, but the orders are right:** keep it open.
   - **People pay and get nothing, or two people get the same seat:** stop new payments or bookings now.
5. **If you stop, stop only the selling.** Keep the rest online with a clear notice, [as Google advises](https://developers.google.com/search/docs/crawling-indexing/pause-online-business). Your payment provider may still have payments to report to the app.
   - **Your own app:** ask your developer or host to switch off only the pay or book button.
   - **Shopify:** private mode closes the shop to new visitors, but [people who are already paying can finish](https://help.shopify.com/en/manual/promoting-marketing/sales/flash-sales). Put your notice in its message.
   - **WooCommerce:** "Coming soon" mode [also hides the cart and the checkout page](https://woocommerce.com/document/configuring-woocommerce-settings/coming-soon-mode/), so it can cut off people who are about to pay. Choose "Apply to store pages only" to keep your other pages open.
6. **Check the money.** First [tell your customers](https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html#tell-customers). Then list all payments without an order. A customer can see an error [while the app continues its work](https://devcenter.heroku.com/articles/error-codes#h12-request-timeout), so do not refund or add anything yet. Wait until the app runs again, then check each one:
   - **At your provider:** is the payment completed, not pending or on hold, and not already refunded?
   - **In your app:** is the order still missing, or there but marked as unpaid? It can arrive late: [Stripe](https://docs.stripe.com/webhooks#automatic-retries) and [PayPal](https://developer.paypal.com/api/rest/webhooks/) can repeat a payment message for up to three days.
   - **Then do one of the two, never both:** if there is still a place or item, add the order or mark the existing one as paid. If not, refund the payment once, at your provider. Write down what you did.
   - **After three days,** look again for doubles, and for refunded customers who still got an order.

**Do not** do these things in this hour:

- **Do not tell people to "just try again" on a payment page.** The first try may have worked.
- **Do not buy a bigger server before you ask what happens.** The change itself can take you offline: [usually less than 2 minutes at Supabase](https://supabase.com/docs/guides/platform/compute-and-disk).
- **Do not change several things at once,** and do not put untested changes live.

## 2. Tell your customers

Do it early, even without a cause. Promise no repair time.

**Now**, on the site, by email or on social media:

> [Booking / checkout] is not working well at the moment. We are working on it.  
> **Did you already pay? Please do not pay again.** We are checking all payments and will write to you if something is wrong with yours.  
> We will post the next update here at [time].

**Afterwards**, to people who paid but got nothing, once you have done [the checks in step 6](https://hunggithubuser.github.io/reliable-backend/blog/breaks-when-everyone-joins-at-once.html#check-the-money):

> Hello [name],  
> On [date] you paid [amount] for [item], but our system did not register it. We are sorry.  
> [Your place is now confirmed. / It is sold out, and we refunded the full amount on [date].]  
> If something is not right, reply to this email.

Paid twice? Use [the steps for a double charge](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html). Two people on one seat? Call both.

## 3. See where it breaks, from your phone

In a private window, try a **simple page** (About, Terms), a **live list** (products, timetable), and **the last step** (go up to the payment page, no further). Already over? Ask two customers how far they got.

![Four patterns. One: nothing opens, not even a simple page. Look first at the app or its server. Two: simple pages open, but the live list and the last step fail. Look first at the database. Three: only the last step, pay or book, fails. Look first at an outside service. Four: every page works but orders are wrong. Look first at two people changing the same thing at once.](https://hunggithubuser.github.io/reliable-backend/blog/img/joins-at-once-where.svg)

My rules of thumb: a first direction, not a diagnosis.

**Is it an outside service?** Look at the status page of [Stripe](https://status.stripe.com/), [PayPal](https://www.paypal-status.com/), [Shopify](https://www.shopifystatus.com/) or your host. All green? You may have reached the limit of your plan: log in and look for a usage warning.

### What the error tells you

- **"Too many connections", "connection pool", "Error establishing a database connection":** the app cannot get a line to its database.
- **429, "Too many requests":** [a limit is refusing you](https://developer.mozilla.org/en-US/docs/Web/HTTP/Reference/Status/429), your own or that of an outside service.
- **503:** often [overloaded](https://developer.mozilla.org/en-US/docs/Web/HTTP/Reference/Status/503).
- **504, or 524 from Cloudflare:** something behind the page [took too long to answer](https://developers.cloudflare.com/support/troubleshooting/http-status-codes/cloudflare-5xx-errors/error-524/).

## 4. Send this to a developer

**Today**, to your developer or your host's support. Gaps are fine:

> Our app has been failing since [time, time zone]. About [number] people are using it. What works: [simple pages]. What fails: [login / list / payment]. The error says: [text].  
> 1. Please save the logs and graphs before any restart.  
> 2. What ran out first: processor, memory, database connections, or a limit of an outside service? Please send me the graph or log line that shows it.  
> 3. What is the smallest safe change that gets us through today, and how do we undo it?

**After that**, for the real repair:

> Our app works with a few users and fails when about [number] use it at once. It must work with [number].  
> 1. Please make it fail on a separate copy with made-up customers, simulated payments and emails switched off, using an automated test that sends many requests at the same time.  
> 2. Fix the cause and show the same test passing. It must also check the saved data.  
> 3. Tell me the cause, and which existing orders may be wrong.

Leave out customer names, card details and passwords. Never run such a test on the live app: it can cause the same outage, and real charges. Stripe also [advises against such tests in its own test environment](https://docs.stripe.com/rate-limits#load-testing).

## What a fix usually involves

- **Something limited is kept busy too long.** For example, each visitor keeps a line to the database while the app waits for a payment company. The example below shows the fix.
- **Two people change the same thing at once.** Both see a free seat, and both save. The database must refuse the second one. A bigger server does not help.
- **More people than you can ever serve at once,** such as a ticket sale. A waiting room, a page that lets people in bit by bit, can help. Until then, send reminders in batches or open in groups.

## An example from my own tests

This is a test, not a client's system. Thirty tasks start at once, and the app has ten lines to its database. Each task needs a slow outside service (a simulated wait of five seconds) and gives up if it gets no line within three seconds.

- **It keeps its line during the slow call:** 10 of 30 succeeded, 20 failed.
- **It makes the slow call first, then takes a line:** all 30 succeeded in 5 seconds, with the same ten lines.

For your developer: [the technical version, with the test](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html).

## How to judge a developer's answer

- **"We need a bigger server."** That can be right. Ask for the graph that shows a full processor or full memory.
- **"We now check that the seat is free before we save."** Not enough: two visitors can both check, and both save. Ask what makes the second one fail.
- **"We no longer keep a database line during the payment."** That can be right. Ask what happens if the payment succeeds and saving the order fails.
- **"The test passes."** Ask how many requests ran at the same time, and whether the test fails on the old code.

## What it costs with me

I find and fix one bug for a fixed price: **$60** (3 days) if you can make it happen whenever you want, **$150** (10 days, or 5 if I may use AI tools) if it only happens sometimes, **$300** (14 days, or 7 if I may use AI tools) if it crosses two services, or a queue and a database. Not sure? Ask before you order.

You get a test that fails first, then the fix, and a short note: the cause, the result of your other tests if they can be run, and what I did not check. If I cannot reproduce the bug, I tell you what I tried, cancel the order, and you get my full price back; Upwork may keep its own client fee. The order goes through Upwork.

I do not do load testing, so I do not promise a number of users, and I do not put the fix live, so you also need someone who can.

### When not to hire me

- **It is down right now.** I do not work on live systems. Call someone who can already get in.
- **Your shop runs on Shopify or WooCommerce.** Ask their support or your host.
- **The server is simply full,** or you want a promise such as "ready for 50,000 visitors".
- **Your app is built with something else.** I take .NET (C#), Ruby on Rails, Node.js/TypeScript and PostgreSQL.

This page cannot find the cause; only a measurement can. Facts about other companies come from the linked pages, read on 25 December 2026. The rest is my advice.

* * *

**When the rush is over and the fault is still there:**

[See how the bug fix works](https://hunggithubuser.github.io/reliable-backend/bugfix.html)

**Or ask me to find and fix the bug:** [email me what happens](mailto:hungduong150698@gmail.com?subject=Breaks%20when%20many%20people%20join&body=Hi%20Hung%2C%0A%0AWhat%20goes%20wrong%2C%20and%20how%20many%20people%20were%20on%3A%20%0AHow%20many%20it%20must%20handle%3A%20%0AWhat%20the%20app%20is%20built%20with%2C%20if%20you%20know%3A%20%0A) (hungduong150698@gmail.com). You do not need to know the cause. Please leave out customer names and card details. I reply within one working day, and I tell you if I cannot help.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
