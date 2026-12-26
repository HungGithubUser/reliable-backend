# Npgsql through PgBouncer transaction pooling: two lock holders, leaked SETs and another client's query result

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with a PostgreSQL + PgBouncer Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html
- Summary: Session advisory locks, SET and LISTEN break, mostly without an error. With max_prepared_statements=0, prepared commands failed or got wrong results.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a PostgreSQL + PgBouncer Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/PgBouncerTransactionModeTests.cs)

You put PgBouncer in transaction pooling mode between Npgsql and PostgreSQL. What breaks, and what do you change?

**Everything that lives on the session breaks, mostly without an error.** In this mode a client gets a server connection for one transaction, then the next client gets it, with whatever was left on it. Tested with Npgsql 10.0.2, PgBouncer 1.26.1 and PostgreSQL 17:

- **Don't use** session advisory locks, plain `SET` or `LISTEN` through it. Use `pg_advisory_xact_lock` and `SET LOCAL`, both inside a transaction, and give leader election and listeners a direct connection.
- **Check that `max_prepared_statements` is not 0.** With 0, prepared commands failed with 42P05, and some returned another client's result. With 200, all were correct. Npgsql prepares only if you call `Prepare()` or set `Max Auto Prepare`, which is [off by default](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/NpgsqlConnectionStringBuilder.cs). If yours runs with 0 and you cannot change that, do neither.
- **Set `No Reset On Close=true`**, as Npgsql's docs ask. The default reset wiped another client's setting and released its lock.
- **Run PgBouncer 1.26.2 or later**, which fixes security bugs in this mode ([details](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html#what-to-do)).

## The results

| Feature | What happened | Loud or silent |
|---|---|---|
| Session advisory lock, pool of 1 | Two instances both got the same lock | Silent |
| Session advisory lock, pool of 2 | Unlock ran on the other server connection, returned `false`; the lock stayed held | A warning only |
| `SET statement_timeout` | Another instance inherited it; its 2-second query was cancelled after 1.2 s | Silent, then an error somewhere else |
| Npgsql default reset on close | One instance's reset wiped another instance's setting and released its advisory lock | Silent |
| Explicit `Prepare()`, `max_prepared_statements=0` | 42P05 "already exists"; with a pool of 2, an instance got another instance's query result | Loud, and silent |
| Automatic preparation, `max_prepared_statements=0` | 3 of 8 connections failed every command with 42P05; in 1 of 3 runs, and in 28 of 40 later ones, a 4th got another instance's result | Both |
| Prepared statements, `max_prepared_statements=200` | All correct; after a migration, some [can fail until `RECONNECT`](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html#what-to-do) | Works |
| `LISTEN` | The notification never arrived | Silent |
| `pg_advisory_xact_lock` | Worked: the second instance waited, then got it | Works |
| `SET LOCAL` | Worked: gone after the transaction | Works |

PgBouncer's docs agree. Its [SQL feature map](https://www.pgbouncer.org/features.html) marks `SET/RESET`, `LISTEN`, `PREPARE / DEALLOCATE` and session-level advisory locks as "Never" for transaction pooling, and says transaction pooling "breaks client expectations of the server *by design*".

### How it was tested

- **Versions:** `postgres:17-alpine` (PostgreSQL 17.12), `edoburu/pgbouncer:v1.26.1-p1` (`SHOW VERSION` on the admin console: PgBouncer 1.26.1), and Npgsql 10.0.2, which comes with Npgsql.EntityFrameworkCore.PostgreSQL 10.0.1. The test in the repository now uses 10.0.4.
- **Setup:** `pool_mode = transaction` on a Testcontainers network. Each scenario gets its own database alias with a pool of 1 or 2 server connections, so sharing is forced and easy to see. Each "instance" is its own `NpgsqlDataSource`, standing in for a separate app instance.
- **Reading the output:** every command also selects `pg_backend_pid()`, so the pid shows which server connection ran it. Lock holders are read from `pg_locks` over a direct connection that bypasses PgBouncer.
- **Setting:** every scenario except section 4 ran with `No Reset On Close=true`. Section 4 compares it with the default.
- **Runs:** the final version ran three times. The results were the same in all three, except the automatic preparation counts, which I give per run. The outputs below are from the third run; only the backend pids differ between runs.

[The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/PgBouncerTransactionModeTests.cs) is in reliable-orders.

## 1. A session advisory lock: two instances both "hold" it

```
A try_lock=True pid=92; B try_lock=True pid=92; holders=92; direct try_lock=False
after both app connections closed, holders=92
unlock#1=True pid=92 holders=92; unlock#2=True pid=92 holders=none
```

With one server connection, instance A took `pg_try_advisory_lock` and instance B took the same lock a moment later. Both got `true`. Both commands ran on server connection 92, and to PostgreSQL that is one session. A session that already holds an advisory lock gets it again; the [PostgreSQL docs](https://www.postgresql.org/docs/17/explicit-locking.html) say a lock "can be acquired multiple times by its owning process". The mutual exclusion you wanted between A and B is gone, and nothing tells you.

A client that bypasses PgBouncer could not take the lock. Closing both app connections did not release it either: the server connection stayed open in PgBouncer's pool, and the lock with it. Because the lock was taken twice, it took two unlocks to free it.

## 2. The unlock runs on another server connection

```
A lock=True pid=89; C in transaction pid=89; A unlock=False pid=90;
notice=[WARNING 01000 you don't own a lock of type ExclusiveLock]; holders after unlock=89
after C commits, B try_lock=True pid=89; holders=89
```

With two server connections, A took the lock on 89. Another request, C, then started a transaction and got 89, so PgBouncer ran A's unlock on 90. There was nothing to unlock there: it returned `false` with a server warning, which Npgsql passes to the `Notice` event and nothing else.

The lock stayed held by 89, with no client holding it. When C committed, B landed on 89 and got the lock without waiting.

This is the case [the advisory lock leader election post](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html) warns about. A leader that thinks it released the lock has not, and the next instance on that server connection becomes a second leader.

## 3. `SET` leaks to the next client

```
A set statement_timeout and search_path on pid=72; B sees statement_timeout=1234ms search_path=tenant_a, public pid=72
B runs pg_sleep(2): 57014 canceling statement due to statement timeout after 1.2 s
```

Instance A ran `SET statement_timeout = '1234ms'` and `SET search_path = tenant_a, public` outside a transaction. Instance B then ran on the same server connection and saw both. B's 2-second query was cancelled after 1.2 seconds with 57014, a timeout B never set. A `search_path` that leaks is worse: B's unqualified table names resolve in A's schema.

The `search_path` leak depends on the version. PgBouncer 1.26.0 and later track `search_path` per client on PostgreSQL 18 and above ([changelog](https://www.pgbouncer.org/changelog.html)). In a quick check of 1.26.1 with PostgreSQL 18.4, `search_path` no longer leaked, but `statement_timeout` still did.

**`SET LOCAL` worked.** Inside A's transaction `statement_timeout` was `1234ms`; after A committed, B saw `0` on the same server connection.

**Passing `statement_timeout` at connect time failed.** With `Options=-c statement_timeout=1234` in the Npgsql connection string, the connection was refused: `08P01: unsupported startup parameter in options: statement_timeout`.

What to do about that error (from the [PgBouncer 1.26.1 docs](https://github.com/pgbouncer/pgbouncer/blob/pgbouncer_1_26_1/doc/config.md), not tested):

- **`ignore_startup_parameters` only hides it.** You can connect, but PgBouncer drops the setting. Since 1.26.1 this list also wins over `track_extra_parameters`, so do not put a parameter in both.
- **`track_extra_parameters` applies it**, from 1.26: PgBouncer sets the value from the connection string each time your client gets a server connection. A plain `SET statement_timeout` after connecting still leaks. Do not use this before 1.26: PostgreSQL does not report `statement_timeout` to clients, and for such a parameter [1.25.1](https://github.com/pgbouncer/pgbouncer/blob/pgbouncer_1_25_1/src/varcache.c) lets you connect but does not set the value on a server connection that is already open.
- **Npgsql's `Search Path=...` is a startup parameter too.** PgBouncer 1.26 applies it by default, also on PostgreSQL 17 and older, where it cannot follow a later `SET search_path`. The [1.26.1 changelog](https://www.pgbouncer.org/changelog.html) mentions reported bugs in this tracking, so test it. Older versions refuse the connection by default.

## 4. Npgsql's default reset hits other clients

```
No Reset On Close=False: Y set statement_timeout=4321ms and took lock=True on pid=84, holders=84;
  X reopens: X sees statement_timeout=0 pid=84; holders now=none; Y sees statement_timeout=0
No Reset On Close=True:  Y set statement_timeout=4321ms and took lock=True on pid=86, holders=86;
  X reopens: X sees statement_timeout=4321ms pid=86; holders now=86; Y sees statement_timeout=4321ms
```

By default Npgsql resets a pooled connection. Its [compatibility docs](https://www.npgsql.org/doc/compatibility.html) say the reset is `DISCARD ALL`, run when a connection goes back to Npgsql's pool, and PostgreSQL's docs say `DISCARD ALL` includes `RESET ALL`, `DEALLOCATE ALL`, `UNLISTEN *` and `pg_advisory_unlock_all()`. Through PgBouncer, that reset runs on whatever server connection it lands on.

**With the default, another client loses its state.** Instance Y set a timeout and took an advisory lock on server connection 84. Instance X, with `No Reset On Close=false`, reopened a connection from its own pool and ran one query, also on 84. Afterwards Y's setting was back to `0` and Y's lock was gone. Y was not told. X had closed its connection before Y set anything, so the reset reached the server with X's next command, not at close.

**With `No Reset On Close=true` on X, state leaks instead.** Y's lock and setting survived, but X now saw Y's timeout: `statement_timeout=4321ms`. That is the leak from section 3. Npgsql's own docs describe the setting as improving performance "at the cost of leaking state".

Neither value is safe while clients create session state. The [Npgsql compatibility page](https://www.npgsql.org/doc/compatibility.html) says that with Npgsql pooling on and PgBouncer in transaction or statement mode, "you need to specify `No Reset On Close=true`", because the reset "makes no sense in these modes". The test shows it is more than wasted work.

## 5. Prepared statements: errors, and another client's result

Npgsql names prepared statements per physical connection, so two instances both call their first explicit `Prepare()` `_p1`. With `max_prepared_statements=0`, PgBouncer passes those names straight to PostgreSQL, where they collide.

### One server connection: an error

```
max_prepared_statements=0: A prepare+run -> A:x:78; B prepare+run -> error 42P05 prepared statement "_p1" already exists
```

B's `Prepare()` failed with 42P05, because A's `_p1` was already there. That one is loud. The next case is not.

### Two server connections: another client's data, no error

```
max_prepared_statements=0: C pins pid=75; A prepare+run -> A:x:76; D pins pid=76;
  B prepare+run -> B:x:75; B runs its prepared command again -> A:x:76
```

I steered the commands with two other clients holding transactions open:

- A prepared its query as `_p1` on 76. B prepared a different query, also as `_p1`, on 75.
- Then B ran its command again and landed on 76. Npgsql thought `_p1` was already prepared, so it sent no new Parse, and PostgreSQL ran A's `_p1` with B's parameter.
- B got back `A:x:76`: A's query, A's data, no error. The two queries had the same parameter types and the same result shape, one text column, so nothing failed to decode.

### Automatic preparation under load: both

Npgsql's automatic preparation (`Max Auto Prepare=10;Auto Prepare Min Usages=2`) does the same thing. Four instances with two workers each ran 1,200 commands against a pool of 2:

| Run | `max_prepared_statements=0` | `max_prepared_statements=200` |
|---|---|---|
| 1 | 600 ok, 450 errors 42P05, **150 wrong results** | 1,200 ok |
| 2 | 749 ok, 451 errors 42P05 | 1,200 ok |
| 3 | 750 ok, 450 errors 42P05 | 1,200 ok |

Each worker ran 150 commands, and the counts are whole workers, except one extra error in run 2: 450 errors is 3 of the 8 connections failing every command, and the 150 wrong results in run 1 are one more connection getting another instance's result on every command. The test asserts only that fewer than 1,200 succeeded with 0, and all 1,200 with 200.

The wrong results appeared in one run of three. They are not rare: in 40 more runs on GitHub's machines (25 December 2026) they appeared in 28, with 131 to 164 wrong results each. But 12 runs had none. That is the problem with them: a test run can pass while production returns another tenant's row.

### The fix: a non-zero `max_prepared_statements`

With `max_prepared_statements=200`, every prepared case was correct, in both the steered test and under load. PgBouncer 1.21 added this "support for protocol-level named prepared statements". Its [config docs](https://www.pgbouncer.org/config.html#max_prepared_statements) say that with a non-zero value, PgBouncer "tracks protocol-level named prepared statements", and that with 0, "prepared statement support for transaction and statement pooling is disabled".

The default is 200 since PgBouncer 1.24.0; before that it was 0, and older images and configs may still run with 0. I set both values explicitly; check what your PgBouncer version and your config file actually use. SQL-level `PREPARE` and `EXECUTE` are not covered: the docs say they "are forwarded straight to Postgres".

## 6. `LISTEN`: the notification never arrives

```
A listened on pid=91; NOTIFY sent directly; A WaitAsync(2 s) returned False, A notifications=0;
then B query pid=91, A query pid=91; A got [], B got []
```

A ran `LISTEN orders_ch` through PgBouncer, on server connection 91. A direct connection sent `NOTIFY orders_ch`. A waited 2 seconds and got nothing. Then B and A each ran a query on 91. Neither got the notification.

A listener through transaction pooling misses notifications, and does not fail. If your outbox relay or cache invalidation uses `LISTEN`, as in [the LISTEN/NOTIFY outbox relay post](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html), connect it straight to PostgreSQL.

## 7. What works: a transaction-scoped advisory lock

```
A try_xact_lock=True pid=87; B try_xact_lock=False pid=88;
B blocking xact_lock still waiting after 1 s=True, got it 1.0 s after asking (A committed at 1 s) on pid=88;
holders=88; after B commits holders=none
```

`pg_advisory_xact_lock` lives as long as the transaction, and a transaction keeps its server connection in transaction mode. A took the lock inside a transaction. B, in its own transaction on another server connection, could not take it. B's blocking call waited until A committed, then got it. After B committed, nobody held it. No leak, no second holder.

The cost is that the lock holds a server connection for as long as you hold the lock. With a pool of 2, two long lock holders block every other client. Keep the work inside the lock short. A long-lived lock, such as leader election, needs its own direct connection instead.

## What to do

- **Create no session state through transaction pooling.** No session advisory locks, no plain `SET`, no `LISTEN`. That is the only setup in this test where nothing leaked. For leader election and listeners, use a direct connection or a session-mode pool. Open the lock connection with `Pooling=false`: [a pooled one can keep the lock after you close it](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html).

- **Then set `No Reset On Close` to `true`, knowing the cost.** Npgsql's docs ask for `true` with PgBouncer, and with it a reset no longer wipes other clients' state, but your own session state can reach them. Npgsql's docs also suggest `Pooling=false`, letting PgBouncer do all the pooling. In 3 of 3 runs it behaved like `No Reset On Close=true`: no reset hit another client, and session state still leaked. I did not measure what a new connection to PgBouncer per use costs.

- **Set `max_prepared_statements` to a non-zero value** if anything prepares statements, including Npgsql's `Max Auto Prepare`. To see the value your PgBouncer runs with, run [`SHOW CONFIG`](https://www.pgbouncer.org/usage.html) on its admin console.

- **If you use prepared statements, run `RECONNECT` after a migration that changes columns**, on the PgBouncer admin console. Without it, about half of the affected prepared queries kept failing with `cached plan must not change result type` in my tests. After an added column, only `select *` queries were affected, and restarting the app did not help. After changing an `int` column to `bigint`, queries that return that column were affected even if they name their columns, in 3 of 3 runs. The [PgBouncer docs](https://www.pgbouncer.org/config.html#max_prepared_statements) give the same advice.

- **Upgrade to PgBouncer 1.26.2 or later.** Its [changelog](https://www.pgbouncer.org/changelog.html) (released 15 December 2026) lists ten security fixes. Two matter most here:

  - CVE-2026-145683: in transaction and statement pooling mode, before 1.26.2, a client with one valid login could execute SQL as another user, in another database.
  - CVE-2026-145681: a double free after an out-of-memory error while handling a Parse message, when `max_prepared_statements` is enabled, in 1.21.0 through 1.26.1.

  The image I tested was 1.26.1, the newest edoburu tag available when I ran it.

- **Use `SET LOCAL` inside a transaction**, never plain `SET`. Or put the setting on the role or database with `ALTER ROLE ... SET` or `ALTER DATABASE ... SET`. Direct connections get it too, so a `statement_timeout` there can stop a migration: set it to 0 in that connection string, with `Options=-c statement_timeout=0`. Only new server connections get it: in 6 of 6 runs a new client still saw the old value until I ran `RECONNECT` on the PgBouncer admin console.

- **Use `pg_advisory_xact_lock`** for short mutual exclusion through PgBouncer. Begin a transaction first, and do the protected work in it. As a single statement without a transaction, the lock is released as soon as that statement ends, and nothing tells you.

- **Prefer a direct connection for EF Core migrations.** Ordinary migrations worked through the transaction-mode pool in a separate test (EF Core 10, 3 of 3 runs), also with `create index concurrently`. Two things went wrong. A plain `SET statement_timeout` in a migration reached the clients that came after it, and `MigrateAsync` could not create a missing database: it failed with a timeout. After a migration that changes a column, the prepared statement advice above applies as well.

EF Core goes through the same Npgsql connection, so the connection string settings above apply to it too. For the other side of pool sizing, see [the Npgsql pool exhaustion test](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html), and for what Npgsql retries, [Npgsql transient errors and retries](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html).

## What this test does not cover

- EF Core queries. The main test uses Npgsql directly; with EF Core I ran only migrations through PgBouncer.
- Statement pooling and session pooling. PgBouncer's feature map marks these features as working in session pooling; I did not run it.
- SQL-level `PREPARE`/`EXECUTE`, `WITH HOLD` cursors, temp tables and `track_extra_parameters`.
- Why the notification was lost. I saw that no client got it, not what PgBouncer did with it.
- That Npgsql's reset was `DISCARD ALL` comes from its docs. I saw its effect, not the statement.
- Real load. Pools of 1 and 2 make sharing certain. With a bigger pool the same things happen less often, which makes them harder to find, not safe.
- One machine, Docker on WSL2, except for the 40 later runs in section 5.

More: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
