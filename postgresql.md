# Your app on PostgreSQL is slow, gets stuck or saves the wrong data

Markdown version of https://hunggithubuser.github.io/reliable-backend/postgresql.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/postgresql.html
- Summary: App stuck on PostgreSQL? Three free queries show who blocks whom. Then fixed-price help: one .NET, Rails or Node.js bug from $60, a review for €180 or €450.

I find the cause in your code and SQL and give you the smallest fix, at a fixed price: one bug in a .NET, Rails or Node.js app from $60, a written review of one code path in a .NET or Rails app for €180, or of a whole service for €450.

[Describe your problem](mailto:hungduong150698@gmail.com?subject=PostgreSQL%20problem&body=Hi%20Hung%2C%0D%0A%0D%0AWhat%20users%20see%2C%20and%20since%20when%3A%20%0D%0AEvery%20time%20or%20only%20sometimes%3A%20%0D%0AVersions%20%28PostgreSQL%2C%20.NET%20or%20Rails%2C%20EF%20Core%20%2F%20Npgsql%20%2F%20Active%20Record%29%3A%20%0D%0A%0D%0AOutput%20of%20the%20three%20queries%2C%20if%20I%20could%20run%20them%3A%0D%0A%0D%0AEXPLAIN%20%28ANALYZE%2C%20BUFFERS%29%20of%20the%20slow%20SELECT%2C%20if%20I%20know%20which%20one%3A%0D%0A)

Or write to hungduong150698@gmail.com. I reply to every email within one working day. One bug fixed costs from $60 (ordered and paid on Upwork); if I cannot reproduce it, you get my full price back, but Upwork may keep its own client fee. A written review costs €180 or €450; if nothing in it is worth acting on, you do not pay. [Compare the sizes](https://hunggithubuser.github.io/reliable-backend/postgresql.html#pricing). Did we meet on Upwork? Then please keep writing to me there.

**Stuck right now?** [Run these three free queries first](https://hunggithubuser.github.io/reliable-backend/postgresql.html#check), then send me what they show.

![Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/hung.jpg)

**I do the work myself.** Duong Quang Hung, .NET backend engineer in Ho Chi Minh City, formerly a backend lead at an international software consultancy. I have worked with PostgreSQL in both .NET and Ruby on Rails systems. [More about me](https://hunggithubuser.github.io/reliable-backend/en.html)

## What you get: an example you can run

This is one of the six findings in my [sample PostgreSQL report](https://github.com/HungGithubUser/postgresql-review-sample/blob/main/REPORT.md), shortened. Yours will have the same parts.

### A slow payment provider uses up every database connection High

**You notice**

On a busy day, checkout hangs for 15 seconds and then fails.

**Evidence**

The code opens a transaction, calls the payment provider, then commits, so each checkout holds a connection during the call. With 120 checkouts at once, a pool of 20 and a provider that needs 4 seconds, 40 failed with "The connection pool has been exhausted".

**Fix**

Read the order, call the provider with no connection held, then mark the order paid in one short statement.

**Result**

0 of 120 failed. The run took 4.1 to 4.5 seconds instead of 16.0 to 16.4.

**Risk**

Medium. If the update fails after the charge, the order stays unpaid. It could before too; the report says what to add.

**Effort**

About 2 hours.

Three more from the same report. A "my orders" page read a table of 2,000,000 orders to show 20; with one new index, the median query time fell from 41–391 ms to 0.7–7.4 ms. 20 buyers got 10 units of stock; after the fix, 10 got them and 10 were told "out of stock". And two workers sent each of 200 messages twice; after the fix, none went out twice.

This is a .NET sample, not client work. I wrote the service for it with AI tools and put four of the six problems in on purpose; a later check found the other two. The tests, fixes and saved output are all in the repository. On Rails? See [a payment bug in a Rails app on PostgreSQL](https://github.com/HungGithubUser/rails-payment-webhook-bugfix), with the test that fails before the fix. That is my own example too, made with AI tools.

## Three queries to run now

They only read PostgreSQL's own statistics, not your tables' contents, and they need no extension. Run them in psql, pgAdmin or any SQL tool, **while the app is slow or stuck**. I ran them on PostgreSQL 14 to 19.

**Best is a user with the role `pg_read_all_stats`.** Your app's own user works too, but the details of other users' sessions stay hidden: an empty `blocker_state` means another user. With an unrelated user, query 1 returned no rows in my test while updates were stuck.

Run each query by hand, a few times at most. Do not put query 1 in a loop or a dashboard: it briefly locks PostgreSQL's own list of locks.

### 1. Who is waiting for whom?

```
SELECT w.pid AS waiting_pid,
       date_trunc('second', now() - w.query_start) AS waiting_for,
       left(w.query, 60) AS waiting_query,
       b.pid AS blocked_by,
       b.state AS blocker_state,
       date_trunc('second', now() - b.xact_start) AS blocker_open_for,
       left(b.query, 60) AS blocker_last_query
FROM pg_stat_activity w
CROSS JOIN LATERAL unnest(pg_blocking_pids(w.pid)) AS x(pid)
LEFT JOIN pg_stat_activity b ON b.pid = x.pid
WHERE w.wait_event_type = 'Lock'
ORDER BY waiting_for DESC;
```

With that role or your app's own user, no rows means that none of your app's queries is waiting for a lock at this moment. With another user, no rows tells you nothing. From my test, some columns left out:

```
 waiting_pid | waiting_for | blocked_by | blocker_state       | blocker_open_for
         683 | 00:00:07    |        610 | idle in transaction | 00:00:10
         685 | 00:00:07    |        683 | active              | 00:00:07
```

Follow `blocked_by` to the session that is not waiting itself. Here it is 610: it changed a row, never committed, and is doing nothing. Copy the output first: `blocker_last_query` is the best clue to the code that left the transaction open.

**Before you end a session, find out what it is.** It can be a migration, an import or a colleague's work, and everything in its open transaction is undone. Only if losing that is fine: `SELECT pg_terminate_backend(610);` with the number from your own output. In my test both updates then went through. `pg_cancel_backend` did not help, because it only stops a running query. It can happen again until the code is fixed.

### 2. What are the connections doing?

```
SELECT state, application_name, count(*) AS connections,
       date_trunc('second', max(now() - state_change)) AS longest,
       current_setting('max_connections') AS server_limit
FROM pg_stat_activity
WHERE backend_type = 'client backend'
GROUP BY state, application_name
ORDER BY connections DESC;
```

Look at `idle in transaction`. If it stays there for seconds, your code opened a transaction and is busy with something else, often a call to another service. That can cause both locks and ["The connection pool has been exhausted"](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html). If all connections together are close to `server_limit`, add up the pool sizes of all your app instances.

### 3. Which tables are read from start to end?

```
SELECT relname AS table_name,
       n_live_tup AS estimated_rows,
       seq_scan AS full_scans,
       seq_tup_read AS rows_read_by_full_scans,
       idx_scan AS index_scans
FROM pg_stat_user_tables
ORDER BY seq_tup_read DESC
LIMIT 10;
```

A large table with a very high `rows_read_by_full_scans` may be missing an index. In my test one page query without an index ran 50 times on 2,000,000 orders: 100,000,000 rows read. On a small table a full scan is normal, and a nightly export also counts. The numbers add up since the statistics were last reset. Do not add or drop an index on these numbers alone: check the query itself first.

Then take the slow SELECT from your application log and run it once with `EXPLAIN (ANALYZE, BUFFERS)` in front of it. This really runs the query, with the same load on the server. Do not do it with an UPDATE, INSERT or DELETE, a `SELECT ... FOR UPDATE`, or a SELECT that calls a function that changes data.

## What to send me

One email is enough. Send what you have; the first line alone is fine.

- **What users see,** since when, and whether it happens every time.
- **Versions:** PostgreSQL, .NET or Rails, and the database library.
- **The output of the three queries.** The third one shows how many rows your tables have.
- **The `EXPLAIN (ANALYZE, BUFFERS)` output** of the slow SELECT, if you know which one it is.

**Please send no personal data:** no table rows, passwords or connection strings. Query texts and plans can contain a name, email address or customer number, so replace those with made-up values.

I reply in writing within one working day: which size below fits, what I still need, or that I cannot help. You decide after that.

[Describe your problem](mailto:hungduong150698@gmail.com?subject=PostgreSQL%20problem&body=Hi%20Hung%2C%0D%0A%0D%0AWhat%20users%20see%2C%20and%20since%20when%3A%20%0D%0AEvery%20time%20or%20only%20sometimes%3A%20%0D%0AVersions%20%28PostgreSQL%2C%20.NET%20or%20Rails%2C%20EF%20Core%20%2F%20Npgsql%20%2F%20Active%20Record%29%3A%20%0D%0A%0D%0AOutput%20of%20the%20three%20queries%2C%20if%20I%20could%20run%20them%3A%0D%0A%0D%0AEXPLAIN%20%28ANALYZE%2C%20BUFFERS%29%20of%20the%20slow%20SELECT%2C%20if%20I%20know%20which%20one%3A%0D%0A)

## Pick a size

### One bug · from $60

You can describe what goes wrong. You get a test that fails because of it, the fix, and a short note: the cause, the result of your other tests if they can be run, and what I did not check. I do not put the fix live, so you also need someone who can. [How it works and an example](https://hunggithubuser.github.io/reliable-backend/bugfix.html)

### One code path · €180

Three days. I check one handler, job or endpoint for duplicate runs, concurrent updates, transactions, retries and slow queries. You get written findings, each with the smallest fix.

### One service · €450

One week; two weeks if you do not want AI tools used on your code. An API and its worker count as one service, up to about 40 places in the code that write to the database. Transactions, concurrency, retries, connection use, slow queries, jobs and outbox. You get a written report with prioritised fixes. Includes a 30-minute walkthrough call.

For one bug: $60 if you can trigger it every time, $150 if it only happens sometimes, $300 across two services. If I cannot reproduce it, I tell you what I tried, cancel the order, and you get my full price back; Upwork may keep its own client fee.

For the €180 and €450 reviews: if the report contains nothing you think is worth acting on, tell me why and you do not pay. You are invoiced after delivery. Serious findings come with a failing test where your setup allows it, otherwise a step-by-step scenario.

**On Rails or Node.js?** The one-bug order covers .NET (not the old .NET Framework 4.x), Rails and Node.js/TypeScript. The two reviews cover .NET and Rails.

**Only slow, not stuck or wrong?** One slow page or query can be a $60 order. First we agree what "fast enough" means. Both reviews look at slow queries in the code they cover. Send me the output first: I will tell you which size fits, or that I cannot help. Tuning the database server itself is not included.

## When this is not the right offer

I am a backend developer, not a database administrator. For replication, backups, major-version upgrades, server tuning or 24/7 cover, choose a PostgreSQL DBA company. If production is down and you need someone on the line now, that is also them. I work on the side where your application meets the database: SQL, Npgsql, EF Core, Marten and Active Record. I do not take healthcare systems.

## Wrong data instead of a stuck app?

| What you see | What my tests showed |
|---|---|
| Stock, balances or counters are wrong after a busy moment | Twenty handlers updated one row at the same moment with EF Core and no concurrency check: 19 of 20 updates vanished without an error. [Test and fixes](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html) |
| A row appears twice after a database hiccup | PostgreSQL froze during SaveChanges. With EnableRetryOnFailure and a database-generated key, the retry inserted the row a second time and reported success. [Test and fix](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html) |
| A background job runs twice | Hangfire on PostgreSQL ran a killed worker's job again after its timeout, 30 minutes by default. [When it happens](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html) |
| Strange results after adding PgBouncer | In transaction mode with one server connection, two instances both got the same session advisory lock. [What is unsafe](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html) |

These are my own tests, not client results. More are in the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html), and the code is in [reliable-orders on GitHub](https://github.com/HungGithubUser/reliable-orders).

## Questions

**What do you need once we start?**

Read-only access to the code and the table definitions, or a ZIP file of them, with passwords and keys removed. It also helps to know your PostgreSQL version, rough row counts, the connection pool settings and how many instances run. I never need production data or credentials.

**What if you cannot reproduce the problem?**

Then I say so. The report keeps apart what a test proved and what I only suspect, and says what to log or measure to settle it. For the one-bug order: if I cannot reproduce it, I tell you what I tried, cancel the order, and you get my full price back; Upwork may keep its own client fee.

**Do you use AI tools?**

Only if you say yes first. With AI tools, parts of your code are sent to the tool's provider, which may keep them under its own terms. So I ask before we start. If you say no, or say nothing, I work without them, and the €450 review takes two weeks instead of one. Either way I check every finding myself.

**Will you sign an NDA?**

Yes. I delete my copy of your code after the work.

**Who does the work, and when?**

I do, with no subcontracting. I work during the afternoon in Central Europe (about 12:00–17:00 CET), in English or Vietnamese.

**Can I see a report on a whole messaging service?**

Yes: [a full sample review](https://hunggithubuser.github.io/reliable-backend/sample-review.html) of my own open-source service.

[Describe your problem](mailto:hungduong150698@gmail.com?subject=PostgreSQL%20problem&body=Hi%20Hung%2C%0D%0A%0D%0AWhat%20users%20see%2C%20and%20since%20when%3A%20%0D%0AEvery%20time%20or%20only%20sometimes%3A%20%0D%0AVersions%20%28PostgreSQL%2C%20.NET%20or%20Rails%2C%20EF%20Core%20%2F%20Npgsql%20%2F%20Active%20Record%29%3A%20%0D%0A%0D%0AOutput%20of%20the%20three%20queries%2C%20if%20I%20could%20run%20them%3A%0D%0A%0D%0AEXPLAIN%20%28ANALYZE%2C%20BUFFERS%29%20of%20the%20slow%20SELECT%2C%20if%20I%20know%20which%20one%3A%0D%0A)

Rather talk first? [Book a 30-min call](https://calendar.google.com/calendar/appointments/schedules/AcZssZ3cji4v46nj5j80hspZmGvLMP129gercpRCP8eV1KLiZqMRVv5ztXBoXTqFyh6J41Hl6kdbFwEH).
