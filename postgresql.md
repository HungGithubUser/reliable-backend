# Your .NET application and PostgreSQL disagree about what was saved

Markdown version of https://hunggithubuser.github.io/reliable-backend/postgresql.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/postgresql.html
- Summary: Fixed-price help when a .NET application on PostgreSQL loses updates, writes rows twice or runs out of connections. Serious findings come with a failing test or a scenario.

Updates that vanish, rows written twice, "the connection pool has been exhausted". I find the cause in your code and SQL, reproduce it on a real PostgreSQL where I can, and give you the smallest fix.

[Describe your problem](mailto:hungduong150698@gmail.com?subject=PostgreSQL%20and%20.NET&body=Hi%20Hung%2C%0A%0AWhat%20goes%20wrong%3A%20%0AHow%20often%2C%20and%20when%20it%20started%3A%20%0AVersions%20%28.NET%2C%20Npgsql%20or%20EF%20Core%2C%20PostgreSQL%29%3A%20%0A) [Book a 30-min call](https://calendar.google.com/calendar/appointments/schedules/AcZssZ3cji4v46nj5j80hspZmGvLMP129gercpRCP8eV1KLiZqMRVv5ztXBoXTqFyh6J41Hl6kdbFwEH)

Or write to hungduong150698@gmail.com. I reply to every email within one working day. One bug fixed costs from $60 (ordered on Upwork); if I cannot reproduce it, I do not charge you. A written review costs €180 or €450; if nothing in it is worth acting on, you do not pay. [Compare the sizes](https://hunggithubuser.github.io/reliable-backend/postgresql.html#pricing)

## What you see, and what I have measured

| What you see | What my tests showed |
|---|---|
| Stock, balances or counters are wrong after a busy moment | Twenty handlers were made to update one row at the same moment with EF Core and no concurrency check: 19 of 20 updates vanished without an error. [Test and fixes](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html) |
| A row appears twice after a database hiccup | PostgreSQL froze during SaveChanges. With EnableRetryOnFailure and a database-generated key, the retry inserted the row a second time and reported success. [Test and fix](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html) |
| "The connection pool has been exhausted" | 30 parallel handlers, a pool of 10, a 3-second wait limit for a connection, and each connection held during a 5-second API call: 20 of 30 failed. With the call made outside the connection, all 30 succeeded. [Test and fix](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html) |
| A background job runs twice | Hangfire on PostgreSQL ran a killed worker's job again after its timeout, 30 minutes by default. [When it happens](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html) |
| Strange results after adding PgBouncer | In transaction mode with one server connection, two instances both got the same session advisory lock. [What is unsafe](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html) |

These are my own tests, not client results. More of them are in the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html), and the code is in [reliable-orders on GitHub](https://github.com/HungGithubUser/reliable-orders).

## Pick a size

### One bug · from $60

You can describe what goes wrong. If you know how to trigger it, tell me. You get a test that fails because of it, the fix, and a short note: the cause, the result of your other tests if they can be run, and what I did not check.

$60 if you can trigger it every time, $150 if it only happens sometimes, $300 across two services. If I cannot reproduce it, I tell you what I tried, cancel the order, and you pay nothing. [How it works and an example](https://hunggithubuser.github.io/reliable-backend/bugfix.html)

### One code path · €180

Three days. I check one handler, job or endpoint for duplicate runs, concurrent updates, transactions and retries. You get written findings, each with the smallest fix.

### One service · €450

One week. Transactions, concurrency, retries, connection use, jobs and outbox. You get a written report with prioritised fixes. Includes a 30-minute walkthrough call.

See what a report looks like: [a sample PostgreSQL report](https://github.com/HungGithubUser/postgresql-review-sample/blob/main/REPORT.md), with tests and fixes you can run. The service was written for the sample, four of its six problems were put in on purpose (a later check found the other two), and AI tools were used to make it. There is also [a full sample review](https://hunggithubuser.github.io/reliable-backend/sample-review.html) of my own open-source service. Serious findings come with a failing test where your setup allows it, otherwise a step-by-step scenario.

For the €180 and €450 reviews: if the report contains nothing you think is worth acting on, tell me why and you do not pay. You are invoiced after delivery.

## What I do not do

I am a backend developer, not a database administrator. For replication, backups, major-version upgrades, server tuning or 24/7 cover, choose a PostgreSQL DBA company. I work on the side where your application meets the database: Npgsql, EF Core, Marten and SQL.

## Questions

**What do you need from me?**

Read-only access to the code and the table definitions, with passwords and keys removed. It also helps to know your PostgreSQL version, rough row counts, the connection pool settings and how many instances run. I never need production data or credentials.

**What if you cannot reproduce the problem?**

Then I say so. The report keeps apart what a test proved and what I only suspect, and says what to log or measure to settle it. For the one-bug order: if I cannot reproduce it, I tell you what I tried, cancel the order, and you pay nothing.

**Do you use AI tools?**

Only if you say yes first. With AI tools, parts of your code are sent to the tool's provider, so I ask before we start. If you say no, or say nothing, I work without them. Either way I check every finding myself.

**Will you sign an NDA?**

Yes. I delete my copy of your code after the work.

**Who does the work?**

I do: Duong Quang Hung, .NET backend engineer in Ho Chi Minh City, formerly a backend lead at Thoughtworks ([more about me](https://hunggithubuser.github.io/reliable-backend/en.html)). No subcontracting. I work during the afternoon in Central Europe (about 12:00–17:00 CET), in English or Vietnamese.

[Describe your problem](mailto:hungduong150698@gmail.com?subject=PostgreSQL%20and%20.NET&body=Hi%20Hung%2C%0A%0AWhat%20goes%20wrong%3A%20%0AHow%20often%2C%20and%20when%20it%20started%3A%20%0AVersions%20%28.NET%2C%20Npgsql%20or%20EF%20Core%2C%20PostgreSQL%29%3A%20%0A) [Book a 30-min call](https://calendar.google.com/calendar/appointments/schedules/AcZssZ3cji4v46nj5j80hspZmGvLMP129gercpRCP8eV1KLiZqMRVv5ztXBoXTqFyh6J41Hl6kdbFwEH)
