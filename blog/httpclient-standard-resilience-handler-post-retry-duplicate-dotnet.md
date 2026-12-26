# HttpClient AddStandardResilienceHandler and POST: an order per attempt, and a timeout for orders that were created

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with an HttpClient test against Kestrel
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html
- Summary: With the defaults, one POST to a 12 s server created 3 orders and the caller got a timeout. What DisableForUnsafeHttpMethods and an idempotency key fix.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [an HttpClient test against Kestrel](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/HttpResilience.Tests/StandardResilienceDuplicatePostTests.cs)

You add `AddStandardResilienceHandler()` to an `HttpClient`, and every call gets timeouts, retries and a circuit breaker. That is what you want for a GET. What does it do to a POST that creates an order?

**It retries the POST too, and each attempt can create another order.** With all defaults, one call from my test client did this:

- **A server that needs 12 seconds: three orders.** The caller got a `TimeoutRejectedException` after 30 seconds.
- **A server that commits and then returns 503: four orders.** The caller got the 503.

Two ways out:

- **Send an idempotency key that the server enforces as unique when it commits.** One order, and in two of three tests the caller got the real result.
- **Turn retries off for POST** with `o.Retry.DisableForUnsafeHttpMethods()`. One order, but the caller still sees a failure for an order that exists. With Aspire, a handler is already there: see [how to change it](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html#aspire).

I measured this with Microsoft.Extensions.Http.Resilience 11.1.0 (Polly 8.7.0) on .NET 10, against a real ASP.NET Core server on a localhost port. The two ways out ran with shorter timeouts, not with the defaults.

## The results

"1 s / 100 ms" means a 1-second attempt timeout and a 100 ms base retry delay; everything else is the default.

| Server | Client | POSTs processed | Orders created | What the caller saw (run 1 / run 2) |
|---|---|---|---|---|
| Slow (12 s), commits | All defaults (10 s attempt, 30 s total, 2 s delay) | 3 | 3 | `TimeoutRejectedException`, timeout `'00:00:30'`, after 30.00 s / 30.00 s |
| Commits, then 503 | All defaults | 4 | 4 | HTTP 503, body `order-4`, after 9.81 s / 8.34 s |
| Slow (1.5 s), commits | Defaults with 1 s attempt, 100 ms delay | 4 | 4 | `TimeoutRejectedException`, timeout `'00:00:01'`, after 4.31 s / 4.40 s |
| Commits, then 503 | Defaults with 1 s / 100 ms | 4 | 4 | HTTP 503, body `order-4`, after 0.50 s / 0.41 s |
| Commits, then 500 | Defaults with 1 s / 100 ms | 4 | 4 | HTTP 500, body `order-4`, after 0.40 s / 0.29 s |
| Commits, 503 once | Defaults with 1 s / 100 ms | 2 | 2 | HTTP 201, body `order-2`, after 0.11 s / 0.11 s |
| Slow (1.5 s), commits | 1 s / 100 ms + `DisableForUnsafeHttpMethods` | 1 | 1 | `TimeoutRejectedException` after 1.01 s / 1.01 s |
| Commits, then 503 | 1 s / 100 ms + `DisableForUnsafeHttpMethods` | 1 | 1 | HTTP 503, body `order-1`, after 0.00 s / 0.00 s |
| Commits, 503 once | 1 s / 100 ms + `DisableForUnsafeHttpMethods` | 1 | 1 | HTTP 503, body `order-1`, after 0.00 s / 0.00 s |
| Slow (1.5 s), commits | 1 s / 100 ms + key, checked at the start only | 3 | 2 | HTTP 200, body `order-1`, after 2.16 s / 2.21 s |
| Slow (1.5 s), commits | 1 s / 100 ms + key, checked at the start and unique at commit | 3 | 1 | HTTP 200, body `order-1`, after 2.22 s / 2.17 s |
| Commits, then 503 | 1 s / 100 ms + key, checked at the start and unique at commit | 4 | 1 | HTTP 503, body `order-1`, after 0.54 s / 0.36 s |
| Commits, 503 once | 1 s / 100 ms + key, checked at the start and unique at commit | 2 | 1 | HTTP 200, body `order-1`, after 0.06 s / 0.07 s |

## What to do

- **Decide per client whether POST may be retried.** For a client that creates things, either send an idempotency key, or call `o.Retry.DisableForUnsafeHttpMethods()` (or `DisableFor(HttpMethod.Post, ...)`). `DisableForUnsafeHttpMethods` also stops retries for PUT and DELETE, which [HTTP defines as idempotent](https://www.rfc-editor.org/rfc/rfc9110.html#name-idempotent-methods); with `DisableFor` you choose the methods. In 11.1.0 both methods fail the build with `EXTEXP0001` until you add `<NoWarn>$(NoWarn);EXTEXP0001</NoWarn>` to a `PropertyGroup` in the project file.
- **Prefer an idempotency key over turning retries off.** You also get one order, but often the real result instead of a failure. The key only helps if the server checks it, so for someone else's API, read their docs first. In a message consumer, do both: make the key from the message id, and turn these retries off, because [the consumer already retries the whole message](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#give-up).
- **Make the key unique where you commit.** Use a unique constraint on the key, in the same transaction as the order. A "have I seen this key?" check at the start is not enough on its own: it let a second order through here. Work before the commit still runs twice, so pass payment calls the same key. See [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) for the same pattern on the message side.
- **Create the key once per business operation, not per attempt,** and set the header on the request yourself, before `SendAsync`. Save the key first, or make it from an id that is already saved: after a crash, a new key makes a second order. In the test it then arrived with every retry: the server matched it on the second and third POST. Avoid making the key in a `DelegatingHandler`: it is new for every `SendAsync` call, so it does not help when your code or your user tries again later. Below the resilience handler it is worse, because your handler then runs once per attempt, on that same request object. If it overwrites the header with a new GUID each time, the key dedupes nothing: in a test, one call then made two orders (503 once) or four (503 always, slow server), on a server that dedupes correctly. Setting the key only if the header is absent, or adding the handler before `AddStandardResilienceHandler`, both gave one order.
- **Treat a timeout or a 5xx on a POST as "unknown", not "failed".** Retry with the same key, or look the order up, before you tell the user it did not work. Keys expire: Stripe can remove them [after 24 hours](https://docs.stripe.com/api/idempotent_requests). Later than that, look the order up first.
- **Catch `TimeoutRejectedException`** (in `Polly.Timeout`). The standard handler throws it when the attempt timeout ends the last attempt, or the 30-second total timeout ends the call.
- **Fit the attempt timeout to the slowest normal response, and the total timeout to the retries.** A POST that takes 12 seconds, with the default 10-second attempt timeout, made three orders here. Above 15 seconds, raise `CircuitBreaker.SamplingDuration` (default 30 seconds) too: it must be at least twice the attempt timeout, or the options [fail validation](https://github.com/dotnet/extensions/blob/v11.1.0/src/Libraries/Microsoft.Extensions.Http.Resilience/Resilience/Internal/Validators/HttpStandardResilienceOptionsCustomValidator.cs).
- **On the server, pass `RequestAborted` to work you can safely stop.** Here the server ignored it, which is common. But stopping is only safe before the commit. After it, the order exists either way.

### With Aspire, change the handler that is already there

The template's `AddServiceDefaults()` [adds the standard handler to every client](https://github.com/dotnet/aspire/blob/release/13.5/src/Aspire.ProjectTemplates/templates/aspire-servicedefaults/Extensions.cs). Another `AddStandardResilienceHandler` on your client [adds a second handler](https://github.com/dotnet/extensions/blob/v11.1.0/src/Libraries/Microsoft.Extensions.Http.Resilience/Resilience/ResilienceHttpClientBuilderExtensions.Resilience.cs), and the first one still retries your POST. Turn the retries off in the `ServiceDefaults` project, or call `RemoveAllResilienceHandlers()` on your client before you add your own (also `EXTEXP0001`).

I tested this with a handler added through `ConfigureHttpClientDefaults`, as the template does, and a server that always answers 503. One POST made 4 orders although the client's own handler had its retries off, and 16 with retries on in both. With either fix it made 1. The retry delay was 50 ms, not the default 2 seconds; with the default, timeouts can make the 16 lower. I did not run the Aspire template itself.

## The setup

The server is a minimal ASP.NET Core app on Kestrel, on `127.0.0.1` and a random port. I did not use `WebApplicationFactory`, because its test server answers in memory, without a socket. With the client's real `SocketsHttpHandler`, a timeout cancels a real request on a real connection, and the server sees the client go away. Every request arrived as HTTP/1.1.

`POST /orders` counts every request it processes and creates an order each time. It can fail in four ways:

- **Slow:** it works for a while, then commits the order. The work does not watch `HttpContext.RequestAborted`, like a database call with its own timeout.
- **503 always:** it commits the order, then returns 503.
- **500 always:** the same with 500.
- **503 once:** it commits the order, then returns 503 on the first response only. Later requests get 201.

Two scenarios use the handler with no overrides at all. There, "slow" means 12 seconds, against the default 10-second attempt timeout and 30-second total timeout. The others change two defaults to stay fast, and "slow" means 1.5 seconds:

```
.AddStandardResilienceHandler(o =>
{
    o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(1);   // default 10 s
    o.Retry.Delay = TimeSpan.FromMilliseconds(100);       // default 2 s
});
```

In both sets, the retry count, backoff type, jitter and the list of transient errors are the defaults. An `OnRetry` callback logs each retry.

The key scenarios send an `Idempotency-Key` header, a new GUID per call. The server dedupes it in one of two ways:

- **Check at the start only:** if an order with this key exists, return it with 200. Otherwise do the work and create one.
- **Check at the start and unique at commit:** the same, plus the commit itself refuses a second order with the same key and returns the first one. In a database this is a unique constraint on the key: catch the violation, roll back, and load the first order.

Each scenario makes one `SendAsync` call. The test waits until the server has finished every request, including the ones the client gave up on. Then it counts the orders and checks what the caller got. The [test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/HttpResilience.Tests/StandardResilienceDuplicatePostTests.cs) ran twice with its final code. All 13 scenarios passed both times, in about a minute (60.0 s and 58.2 s).

## 1. A slow server: an order per attempt, and the caller gets a timeout

The slow scenario with all defaults, as the test prints it (run 1):

```
Scenario: fault Slow, retries StandardDefaults, idempotency key None, timings Defaults (server slow work 12.0 s)
  OnRetry at 10.00 s: attempt 1 ended with TimeoutRejectedException, next attempt in 995 ms
  OnRetry at 21.00 s: attempt 2 ended with TimeoutRejectedException, next attempt in 2251 ms
  Caller saw after 30.00 s: TimeoutRejectedException: The operation didn't complete within the allowed timeout of '00:00:30'.
  Server POSTs processed: 3, orders created: 3, in flight after drain: 0
  POST 1 (HTTP/1.1) arrived at 0.00 s: created order-1 at 12.00 s, returned 201, client had aborted: True
  POST 2 (HTTP/1.1) arrived at 11.00 s: created order-2 at 23.00 s, returned 201, client had aborted: True
  POST 3 (HTTP/1.1) arrived at 23.26 s: created order-3 at 35.25 s, returned 201, client had aborted: True
```

The first attempt hit the 10-second attempt timeout. The handler cancelled the request and, after a jittered delay, sent a new one. The second attempt timed out at 21.00 s (run 1) and 21.57 s (run 2). The third attempt started at 23.26 s and 22.81 s. At 30.00 s the 30-second total timeout ended the call, in the middle of that third attempt. So: three POSTs, three orders, in both runs.

The server saw every cancellation: `RequestAborted` was set on all three requests. But its work did not watch that token, so it carried on and committed. The third order was committed at 35.25 s and 34.81 s, about five seconds after the caller had already got its timeout.

Whether it is two or three orders with the defaults depends on the jitter. If the two delays add up to 10 seconds or more, the third attempt never starts. Here they added up to 3.2 s and 2.8 s.

With the 1-second attempt timeout and a 1.5-second server, the total timeout was never reached. All four attempts ran, and all four committed: four orders, from one call.

### The caller sees a Polly exception, and none of the orders

The message was "The operation didn't complete within the allowed timeout of '00:00:30'" with the defaults, and '00:00:01' with the short attempt timeout. `TimeoutRejectedException` is not a `TaskCanceledException` or an `HttpRequestException`, so a `catch` written for plain `HttpClient` misses it.

A timeout means "I stopped waiting". It does not mean "it did not happen". This is the same lesson as [Kafka's ProduceAsync timing out on a message that was written](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html).

## 2. 503 or 500 after the commit: four orders

When the server committed and then returned 503, the handler retried three times. Each retry committed another order. With all defaults, the logged delays were 1.3, 3.5 and 4.9 seconds (run 1) and 2.7, 1.4 and 4.2 seconds (run 2). The caller got the last response, a 503 with `order-4`, after 9.81 and 8.34 seconds. With the 100 ms delay it took about half a second. 500 behaved the same.

The caller got a response, not an exception: when the retries ran out, the handler returned the last response. So code that checks `IsSuccessStatusCode` sees a failure and may tell the user to try again. If the user does, that is at least a fifth order.

### 503 once: two orders behind a clean 201

The first attempt committed and got a 503. The retry committed again and got a 201. The caller saw a clean 201 with `order-2`. Nothing in the response says that `order-1` exists too.

## 3. `DisableForUnsafeHttpMethods`: one order, and the caller still does not know

With retries off for POST, every scenario made exactly one POST and one order. The duplicates are gone. The wrong answer is not:

- **The slow call** threw `TimeoutRejectedException` after 1.01 seconds. The server committed the order at 1.50 s in both runs, half a second after the client had gone.
- **The 503 calls** returned 503, and the order existed.

If the caller now retries by hand, or shows "failed, try again", you get the duplicate anyway.

The attempt timeout still applies to POST. If a POST may take longer than 10 seconds, the attempt timeout (and the 30-second total) needs to fit that.

## 4. An Idempotency-Key, checked at the start only: still two orders

The first attempt arrived at 0 s and committed at 1.50 s. The retry arrived at 1.14 s (run 1) and 1.09 s (run 2). At that moment there was no order with that key yet. So it did the work too, and committed `order-2` at 2.64 s and 2.58 s. The third attempt arrived at 2.16 s and 2.21 s, found `order-1`, and returned it with 200.

The caller got a 200 with `order-1` and was happy. The server had two orders. A check at the start does not cover a retry that arrives while the first request is still working. With a retrying client, that happens whenever the server's work takes longer than the attempt timeout plus the backoff.

## 5. The key, also unique at commit: one order, and the caller gets it

The retry that arrived during the first request did its work, reached the commit, found `order-1` and returned it. One order in every scenario. What the caller got:

- **Slow:** the third attempt found the order at the start and returned 200 with `order-1`, after 2.22 and 2.17 seconds.
- **503 once:** the retry returned 200 with `order-1`.
- **503 always:** still a 503 with `order-1`, after four attempts. In a separate test the server then recovered, and a later call with the same key got 200 with `order-1`, and no new order. With a new key it made a second order. So keep the key with the operation until you know the result.

In the first two the retries helped: they turned a timeout and a 503 into the real result.

## Why this happens: the docs and the source

- **POST is retried by default, and the docs say so:** "By default, the standard resilience handler is configured to make retries for all HTTP methods. For some applications, such behavior could be undesirable or even harmful. For example, if a POST request inserts a new record to a database, then making retries for such a request could lead to data duplication." ([Build resilient HTTP apps](https://learn.microsoft.com/en-us/dotnet/core/resilience/http-resilience), section "Disable retries for a given list of HTTP methods")
- **The retry rule looks only at the outcome, not at the method.** In [HttpRetryStrategyOptions.cs](https://github.com/dotnet/extensions/blob/v11.1.0/src/Libraries/Microsoft.Extensions.Http.Resilience/Polly/HttpRetryStrategyOptions.cs): `ShouldHandle = args => new ValueTask<bool>(HttpClientResiliencePredicates.IsTransient(args.Outcome, args.Context.CancellationToken));`
- **What counts as transient:** "HTTP status codes 408, 429, 500 and above, as well as HttpRequestException and TimeoutRejectedException" (the same file), plus an HttpClient connection timeout. In [HttpClientResiliencePredicates.cs](https://github.com/dotnet/extensions/blob/v11.1.0/src/Libraries/Microsoft.Extensions.Http.Resilience/Polly/HttpClientResiliencePredicates.cs) the status check is `statusCode >= InternalServerErrorCode || response.StatusCode == HttpStatusCode.RequestTimeout || statusCode == TooManyRequests`. `IsHttpConnectionTimeout` adds an `OperationCanceledException` with an inner `TimeoutException` while the caller's own token is not cancelled.
- **One call is at most 4 attempts**, if the 30-second total allows them. Polly has `DefaultRetryCount = 3` and `DefaultBaseDelay = TimeSpan.FromSeconds(2)` ([RetryConstants.cs](https://github.com/App-vNext/Polly/blob/8.7.0/src/Polly.Core/Retry/RetryConstants.cs)). The HTTP options switch to exponential backoff with jitter.
- **The attempt timeout is 10 seconds:** `Timeout = TimeSpan.FromSeconds(10)` in [HttpStandardResilienceOptions.cs](https://github.com/dotnet/extensions/blob/v11.1.0/src/Libraries/Microsoft.Extensions.Http.Resilience/Resilience/HttpStandardResilienceOptions.cs). The total timeout is Polly's default of 30 seconds.
- **A timed-out attempt is retried, because the attempt timeout is inside the retry.** From the outside in: rate limiter, total timeout, retry, circuit breaker, attempt timeout ([the handler's source](https://github.com/dotnet/extensions/blob/v11.1.0/src/Libraries/Microsoft.Extensions.Http.Resilience/Resilience/ResilienceHttpClientBuilderExtensions.StandardResilience.cs)). The total timeout is outside the retry, so it can end the call in the middle of an attempt.
- **Every attempt sends the same request object.** [ResilienceHandler.cs](https://github.com/dotnet/extensions/blob/v11.1.0/src/Libraries/Microsoft.Extensions.Http.Resilience/Resilience/ResilienceHandler.cs) stores the request in the resilience context and passes `context.GetRequestMessage() ?? request` to the inner handler on each attempt.
- **`DisableForUnsafeHttpMethods()`** "disables retries for POST, PATCH, PUT, DELETE, and CONNECT requests" (docs). It is in [HttpRetryStrategyOptionsExtensions.cs](https://github.com/dotnet/extensions/blob/v11.1.0/src/Libraries/Microsoft.Extensions.Http.Resilience/Polly/HttpRetryStrategyOptionsExtensions.cs) in 11.1.0. It wraps the predicate: when the outcome is transient, it returns `!methods.Contains(request.Method)`. The class is marked `[Experimental]`.

## What this test does not cover

- Other versions or load: this was one client and one server, on localhost, in two runs of the final test.
- The defaults for every scenario. With all defaults I ran only two: the 12-second server and 503 after commit. The `DisableForUnsafeHttpMethods` and idempotency-key scenarios ran only with the short timings.
- The circuit breaker and the rate limiter. With the breaker's defaults (10% failures, at least 100 requests in 30 s) one call cannot open it; the rate limiter's default is not hit by one call either. Under real load, an open breaker would stop some of these retries.
- The `Retry-After` header, which the handler honours by default. The server did not send it.
- The retry budget (`UseBudgetedRetries`), marked experimental in 11.1.0.
- `AddStandardHedgingHandler`. Hedging sends extra attempts in parallel, which should make POST duplicates more likely, not less.
- Connection failures and 408/429 responses. Only slow responses, 500 and 503 were tested.
- A real database. The server kept orders in memory, and "unique at commit" was a lock and a dictionary standing in for a unique constraint.
- Other timing for "check at the start only". The retry arrived before the first request committed. With a faster server, or a longer backoff, it would find the order and return it. The race is what matters, not the exact count.
- HTTP/2 and HTTP/3.

More: [a Kafka produce that timed out but was written](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html), [EF Core retry on failure and a silent duplicate insert](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html), [a COMMIT that failed but committed](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html) and [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
