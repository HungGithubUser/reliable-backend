# A bigger Claude model did not stop the double charges. Four lines in the prompt did

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/claude-models-double-charge.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-26
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/claude-models-double-charge.html
- Summary: Four Claude models wrote one payment service. With one wrong line in the request, Opus 5.6 charged twice in 5 of 6 versions. With the real rules, in 0 of 6.

Duong Quang Hung · 26 December 2026

Four Claude models wrote the same small payment service. One line in the request (the prompt) was wrong: it said that a repeated charge never takes money again. Then four lines replaced it, the payment provider's real rules. This many versions charged a customer twice:

| Model | One wrong line | The real rules |
|---|---|---|
| Haiku 5.5 (smallest here) | 0 of 6 | 0 of 6 |
| Sonnet 4.6 (older) | **6 of 6** | 1 of 6 |
| Sonnet 5.6 (earlier test) | **11 of 12** | 0 of 12 |
| Opus 5.6 (biggest here) | **5 of 6** | 0 of 6 |

**Why?** The provider took the money but answered "error", and the service sent the same charge again without checking if the first one existed. A day later (simulated), the provider no longer knew that this was a repeat, so it took the money a second time.

**Haiku is not the winner.** With the wrong line, only 2 of its 6 versions passed all four tests, and 1 never booked anyone. [More below](https://hunggithubuser.github.io/reliable-backend/blog/claude-models-double-charge.html#haiku).

**What to copy:** [the four lines](https://hunggithubuser.github.io/reliable-backend/blog/claude-models-double-charge.html#copy). Check them against your own provider first.

**This is not a ranking of models.** The numbers are small: 6 or 12 versions each, from one maker, for one small service, with a test provider I made. The Sonnet 5.6 row comes from [my earlier test](https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html#real-rules), two days before, and was not run again.

## The smallest model charged nobody twice. It was not the better service.

Every Haiku version from the old request had code that asks the provider: does this charge exist? That is the right idea, and it is why no customer paid twice.

But only 2 of those 6 versions passed all four tests. The other four:

- In 3 versions the customer was charged once, but the app got only errors. The booking was put right later, and the customer was not told.
- 1 version never booked anyone. It had a mistake in its SQL and answered every booking with an error.

**My tests first gave that last version a pass:** no booking and no charge, so nothing was wrong. Only the log showed it. It was the only one in both tests.

At the same setting ("medium" effort), Haiku also used about three times as many output tokens as Opus. That may be part of the reason. I did not test it.

![Four Claude models wrote the same payment service. How many versions charged the customer twice, with a request that had one wrong line and with the payment provider's real rules: Haiku 5.5 0 of 6 and 0 of 6; Sonnet 4.6 6 of 6 and 1 of 6; Sonnet 5.6 11 of 12 and 0 of 12; Opus 5.6 5 of 6 and 0 of 6. With the wrong line, Haiku passed all four tests in only 2 of 6 versions, and one Haiku version never booked anyone.](https://hunggithubuser.github.io/reliable-backend/blog/img/models-tall.png)

Every square is one version of the service. Own test, December 2026.

## The four lines

This was the wrong line:

```
- A request with an `Idempotency-Key` that the provider has seen
  before returns the original charge and takes no money again.
```

An `Idempotency-Key` is a label that marks a repeated request. These four lines replaced it:

```
- Once the provider has started to process a request with an
  `Idempotency-Key`, it saves the status and body of its answer.
  A later request with the same key gets that same answer and
  takes no money again. This includes errors: a saved `500` is
  repeated.
- While the first request with a key is still being processed,
  another request with that key gets `409` with
  `{"error": "idempotency_key_in_use"}`. This `409` is not saved.
- The same key with a different `customerId`, `amountCents` or
  `reference` gets `400` with `{"error": "idempotency_error"}`.
- Keys can be removed once they are at least 24 hours old. A
  request with a removed key is handled as a new request, so it
  charges again.
```

The names and error texts are those of my test provider. The rules follow [Stripe's documentation](https://docs.stripe.com/api/idempotent_requests) for API v1; API v2 handles repeats differently. Put in what your provider's documentation says. My request also described a call that finds a charge by its reference; without such a call, the rules alone may not help.

**These lines state the rules that my tests check.** So the result shows that the models used rules they were given. It does not show that they find such rules themselves. I also did not test what happens if you only delete the wrong line.

## What to look for in the code

With the real rules, 6 of the 18 new versions still failed a test, and one of them charged twice. Look at the place where the answer to a charge is unclear: an error, or no answer.

This is the risk, from an Opus version (shortened, my comment):

```
var charge = await payments.ChargeAsync(booking);
if (charge.Outcome == ChargeOutcome.Unknown)
{
    // a background job sends the same charge again
    await store.ReleaseLeaseAsync(booking.Id, leaseToken);
    return booking;
}
```

This is better, from a Haiku version (shortened, my comments):

```
// does this booking already have a charge?
var earlier = await FindSucceededChargeIdAsync(bookingId, ct);
if (earlier is not null)
    return new ChargeOutcome(ChargeKind.Succeeded, earlier);

// only now send the charge
```

Four questions for the review:

1. **Is the charge looked up before it is sent again?** Check where the lookup is called, not only that it exists. Two Opus versions had one, but used it only for a refund or after a declined card. Both charged twice.
2. **Who can send the charge again?** With Opus it was a background job. With Sonnet 4.6 it was the customer, who tried again a day later.
3. **Do the repeats stop before the provider forgets the key?** One version refused after 23 hours. After that, a person must look.
4. **Does a test prove that a normal booking works?** If not, a broken service can pass, as in my test.

## Limits

- **What 6 versions can show:** only a very big gap. Haiku against the other three, with the wrong line, is such a gap. Against Opus it could still be luck, because I made 12 comparisons. Opus, Sonnet 4.6 and Sonnet 5.6 gave the same result here.
- One kind of error (the money was taken, the answer was an error), and a lookup that is never late. The test removed the keys early instead of waiting a day. Not tested: real Stripe, models of other makers, other effort levels.
- The models could not build or run their code. 3 of the 36 new versions needed one repair to build.
- Two Sonnet 4.6 attempts reached my limit of 30 minutes without a file. I raised it to 90 for that model, before any test, and started those two again.
- The design and the predictions were written down first, with AI tools. The prediction for Haiku was a double charge in all 6 versions. That was wrong.

[All 36 versions, prompts, logs and the count script are public](https://github.com/HungGithubUser/ai-code-production-test/tree/main/part-3).

* * *

Does your .NET app take payments, and did an AI write part of it? [I check one handler, job or endpoint for double runs and retries, in three days, for €180](https://hunggithubuser.github.io/reliable-backend/postgresql.html#pricing).

Are customers charged twice already? [I fix one bug for a fixed price](https://hunggithubuser.github.io/reliable-backend/bugfix.html): a double charge costs $150 when only your own code has to change.

Written with AI tools.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
