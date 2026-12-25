# The .NET Message Processing Reliability Checklist

Markdown version of https://hunggithubuser.github.io/reliable-backend/checklist.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/checklist.html
- Summary: 40 checks that catch lost messages, double charges, out-of-order events and silent data corruption in event-driven .NET systems. Free PDF.

40 checks that catch lost messages, double charges, out-of-order events and silent data corruption in event-driven .NET systems built on Kafka and PostgreSQL. Free PDF, no signup.

[Download the PDF](https://hunggithubuser.github.io/reliable-backend/dotnet-reliability-checklist.pdf)

## What is inside

- **Publishing:** transactional outbox, relay behaviour, producer settings.
- **Consuming:** idempotency in the same transaction, offset commits, idempotency keys downstream.
- **Failure handling:** transient vs permanent errors, backoff with jitter, dead letters with replay.
- **Ordering:** keys, partitioners, partition counts, consumer parallelism.
- **Concurrency:** expected versions, retrying the decision, ETag and If-Match.

Each section links to a full article with runnable code from [reliable-orders](https://github.com/HungGithubUser/reliable-orders). Score yourself with the guide on page 2.

## Rather have the 40 checks run on your system?

That is the [message-processing reliability review](https://hunggithubuser.github.io/reliable-backend/review.html): I go through your consumers, outbox and retries with this checklist, show the serious findings with a failing test where your setup allows it, otherwise a step-by-step scenario, and hand you a short written report. €180 for one consumer, €450 for one service, and no fee if it finds nothing worth fixing. [See a sample report](https://hunggithubuser.github.io/reliable-backend/sample-review.html).

## Want new articles by email?

[Sign up here](https://docs.google.com/forms/d/e/1FAIpQLScuiLcnonIuQvZKvSSA7kplNu-5j4JjPg8kaNc-X67jQmnkmA/viewform): one short email per new article, no spam, unsubscribe any time. Or follow by [RSS](https://hunggithubuser.github.io/reliable-backend/blog/feed.xml).
