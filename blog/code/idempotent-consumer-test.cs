#:package Npgsql@10.0.4
#:package Npgsql.EntityFrameworkCore.PostgreSQL@10.0.3
#:package Microsoft.EntityFrameworkCore.SqlServer@10.0.4
#:property PublishAot=false
// Tests behind https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#proof
// Two copies of a message at once, a crash around a call to another system, and a frozen copy.
// Needs PostgreSQL and SQL Server (use empty test databases: the tables are dropped and created again):
//   PG='Host=...;Username=...;Password=...;Database=...' MS='Server=...;Database=lab;...' dotnet run idempotent-consumer-test.cs
// The "payment provider" is two tables, written on their own connection:
// provider_requests = every request it received, provider_refunds = what it did (one per idempotency key).
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

const string ConsumerName = "refunds";
var pg = Environment.GetEnvironmentVariable("PG")!; var ms = Environment.GetEnvironmentVariable("MS")!;
await using var db = NpgsqlDataSource.Create(pg);
var ct = CancellationToken.None;

async Task Exec(string sql, params object[] a) { await using var c = db.CreateCommand(sql); foreach (var x in a) c.Parameters.Add(new NpgsqlParameter { Value = x }); await c.ExecuteNonQueryAsync(); }
async Task<long> Count(string sql, params object[] a) { await using var c = db.CreateCommand(sql); foreach (var x in a) c.Parameters.Add(new NpgsqlParameter { Value = x }); return Convert.ToInt64(await c.ExecuteScalarAsync()); }
async Task CallProvider(Guid messageId, string key)
{
    await Exec("insert into provider_requests (message_id, key) values ($1, $2)", messageId, key);
    await Exec("insert into provider_refunds (key, message_id) values ($1, $2) on conflict do nothing", key, messageId);
}
async Task Effect(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id)
{
    await using var c = new NpgsqlCommand("insert into effects (message_id) values ($1)", conn, tx); c.Parameters.Add(new NpgsqlParameter { Value = id }); await c.ExecuteNonQueryAsync();
}

// The page's Npgsql block, with a call to the provider inside. `die` says where the process kills itself.
async Task<bool> InsertFirst(Guid messageId, string die = "", int slowMs = 0, Func<string>? key = null)
{
    key ??= () => $"refund:{messageId}";
    await using var conn = await db.OpenConnectionAsync(ct);
    await using var tx = await conn.BeginTransactionAsync(ct);
    await using (var claim = new NpgsqlCommand(
        "insert into processed_messages (consumer, message_id) values ($1, $2) on conflict do nothing", conn, tx))
    {
        claim.Parameters.Add(new NpgsqlParameter { Value = ConsumerName });
        claim.Parameters.Add(new NpgsqlParameter { Value = messageId });
        if (await claim.ExecuteNonQueryAsync(ct) == 0) return false;
    }
    if (die == "commit-first") { await Effect(conn, tx, messageId); await tx.CommitAsync(ct); Process.GetCurrentProcess().Kill(); }
    await CallProvider(messageId, key());
    if (slowMs > 0) await Task.Delay(slowMs);
    if (die == "after-call") Process.GetCurrentProcess().Kill();
    await Effect(conn, tx, messageId);
    await tx.CommitAsync(ct);
    return true;
}

// The common variant: select first, record the id at the end. The unique key is there.
async Task<bool> CheckFirst(Guid messageId, int slowMs)
{
    await using var conn = await db.OpenConnectionAsync(ct);
    await using var tx = await conn.BeginTransactionAsync(ct);
    await using (var q = new NpgsqlCommand("select 1 from processed_messages where consumer = $1 and message_id = $2", conn, tx))
    { q.Parameters.Add(new NpgsqlParameter { Value = ConsumerName }); q.Parameters.Add(new NpgsqlParameter { Value = messageId }); if (await q.ExecuteScalarAsync(ct) is not null) return false; }
    await CallProvider(messageId, Guid.NewGuid().ToString());
    await Task.Delay(slowMs);
    await Effect(conn, tx, messageId);
    await using (var i = new NpgsqlCommand("insert into processed_messages (consumer, message_id) values ($1, $2)", conn, tx))
    { i.Parameters.Add(new NpgsqlParameter { Value = ConsumerName }); i.Parameters.Add(new NpgsqlParameter { Value = messageId }); await i.ExecuteNonQueryAsync(ct); }
    await tx.CommitAsync(ct);
    return true;
}

// The page's EF Core block (PostgreSQL), and the SQL Server form that the page describes.
async Task<bool> EfPg(Guid messageId, int slowMs)
{
    await using var db2 = new Ctx(new DbContextOptionsBuilder<Ctx>().UseNpgsql(pg).Options);
    await using var tx = await db2.Database.BeginTransactionAsync(ct);
    var claimed = await db2.Database.ExecuteSqlAsync(
        $"insert into processed_messages (consumer, message_id) values ({ConsumerName}, {messageId}) on conflict do nothing", ct);
    if (claimed == 0) return false;
    await CallProvider(messageId, Guid.NewGuid().ToString());
    await Task.Delay(slowMs);
    db2.Effects.Add(new Effect { MessageId = messageId });
    await db2.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return true;
}
async Task<bool> EfMs(Guid messageId, int slowMs)
{
    await using var db2 = new Ctx(new DbContextOptionsBuilder<Ctx>().UseSqlServer(ms).Options);
    await using var tx = await db2.Database.BeginTransactionAsync(ct);
    try
    {
        await db2.Database.ExecuteSqlAsync($"insert into processed_messages (consumer, message_id) values ({ConsumerName}, {messageId})", ct);
    }
    catch (SqlException ex) when (ex.Number is 2627 or 2601) { Console.WriteLine($"      SqlException {ex.Number}"); return false; }
    await CallProvider(messageId, Guid.NewGuid().ToString());
    await Task.Delay(slowMs);
    db2.Effects.Add(new Effect { MessageId = messageId });
    await db2.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return true;
}

if (args is ["child", var mode, var gid, var keyMode])
{
    await InsertFirst(Guid.Parse(gid), mode, key: keyMode == "fresh" ? () => Guid.NewGuid().ToString() : null);
    return;
}

await Exec("""
    drop table if exists processed_messages, effects, provider_requests, provider_refunds;
    create table processed_messages (consumer text not null, message_id uuid not null, processed_at timestamptz not null default now(), primary key (consumer, message_id));
    create table effects (id bigint generated always as identity primary key, message_id uuid not null);
    create table provider_requests (message_id uuid not null, key text not null);
    create table provider_refunds (key text primary key, message_id uuid not null);
    """);
await using (var m = new SqlConnection(ms.Replace("Database=lab", "Database=master"))) { await m.OpenAsync(); await using var c = new SqlCommand("if db_id('lab') is null create database lab", m); await c.ExecuteNonQueryAsync(); }
await using (var m = new SqlConnection(ms)) { await m.OpenAsync(); await using var c = new SqlCommand("drop table if exists processed_messages; drop table if exists effects; create table processed_messages (consumer nvarchar(100) not null, message_id uniqueidentifier not null, processed_at datetimeoffset not null default sysdatetimeoffset(), primary key (consumer, message_id)); create table effects (id bigint identity primary key, message_id uniqueidentifier not null)", m); await c.ExecuteNonQueryAsync(); }

async Task<string> Try(Func<Task<bool>> f) { try { return await f() ? "applied" : "skipped"; } catch (Exception e) { return e.GetType().Name + " " + ((e as PostgresException)?.SqlState ?? (e.InnerException as PostgresException)?.SqlState ?? e.Message); } }
async Task Report(string name, int run, Guid id, string outcome, bool sqlServer = false)
{
    long effects;
    if (sqlServer) { await using var m = new SqlConnection(ms); await m.OpenAsync(); await using var c = new SqlCommand("select count(*) from effects where message_id = @i", m); c.Parameters.AddWithValue("@i", id); effects = Convert.ToInt64(await c.ExecuteScalarAsync()); }
    else effects = await Count("select count(*) from effects where message_id = $1", id);
    Console.WriteLine($"{name} | run {run} | requests to provider {await Count("select count(*) from provider_requests where message_id = $1", id)} | refunds made {await Count("select count(*) from provider_refunds where message_id = $1", id)} | rows changed {effects} | {outcome}");
}
async Task Child(string mode, Guid id, string key)
{
    var p = Process.Start(new ProcessStartInfo("dotnet", [Environment.GetCommandLineArgs()[0], "child", mode, id.ToString(), key]))!; await p.WaitForExitAsync();
    Console.WriteLine($"      child exit code {p.ExitCode}");
}

Console.WriteLine($".NET {Environment.Version}, PostgreSQL {await Text("show server_version")}, Npgsql 10.0.4");
async Task<string> Text(string s) { await using var c = db.CreateCommand(s); return (string)(await c.ExecuteScalarAsync())!; }

for (var run = 1; run <= 5; run++)
{
    var id = Guid.NewGuid();
    var r = await Task.WhenAll(Try(() => CheckFirst(id, 500)), Try(() => CheckFirst(id, 500)));
    await Report("A two copies at once, select first", run, id, string.Join(", ", r));
    id = Guid.NewGuid();
    r = await Task.WhenAll(Try(() => InsertFirst(id, "", 500, () => Guid.NewGuid().ToString())), Try(() => InsertFirst(id, "", 500, () => Guid.NewGuid().ToString())));
    await Report("B two copies at once, insert first (Npgsql)", run, id, string.Join(", ", r));
    id = Guid.NewGuid();
    r = await Task.WhenAll(Try(() => EfPg(id, 500)), Try(() => EfPg(id, 500)));
    await Report("C two copies at once, insert first (EF Core, PostgreSQL)", run, id, string.Join(", ", r));
    id = Guid.NewGuid();
    r = await Task.WhenAll(Try(() => EfMs(id, 500)), Try(() => EfMs(id, 500)));
    await Report("D two copies at once, insert first (EF Core, SQL Server)", run, id, string.Join(", ", r), true);
    id = Guid.NewGuid();
    await Child("after-call", id, "fresh"); var again = await Try(() => InsertFirst(id, key: () => Guid.NewGuid().ToString()));
    await Report("E killed after the call, before the commit, new key per attempt", run, id, "redelivery " + again);
    id = Guid.NewGuid();
    await Child("after-call", id, "derived"); again = await Try(() => InsertFirst(id));
    await Report("F killed after the call, before the commit, key from message id", run, id, "redelivery " + again);
    id = Guid.NewGuid();
    await Child("commit-first", id, "derived"); again = await Try(() => InsertFirst(id));
    await Report("G commit first, killed before the call", run, id, "redelivery " + again);
}

// A copy that freezes inside its transaction: how long does the other one wait?
foreach (var limit in new[] { "0", "3s" })
    for (var run = 1; run <= 3; run++)
    {
        var id = Guid.NewGuid();
        await using var conn = await db.OpenConnectionAsync(); await using (var s = new NpgsqlCommand($"set idle_in_transaction_session_timeout = '{limit}'", conn)) await s.ExecuteNonQueryAsync();
        var tx = await conn.BeginTransactionAsync();
        await using (var c = new NpgsqlCommand("insert into processed_messages (consumer, message_id) values ($1, $2) on conflict do nothing", conn, tx)) { c.Parameters.Add(new NpgsqlParameter { Value = ConsumerName }); c.Parameters.Add(new NpgsqlParameter { Value = id }); await c.ExecuteNonQueryAsync(); }
        await Effect(conn, tx, id);
        var sw = Stopwatch.StartNew(); double waited = 0;
        var other = Task.Run(async () => { var o = await Try(() => InsertFirst(id)); waited = sw.Elapsed.TotalSeconds; return o; });
        await Task.Delay(10_000); // the freeze
        string first; try { await tx.CommitAsync(); first = "committed"; } catch (Exception e) { first = "commit failed: " + ((e as PostgresException)?.SqlState ?? e.GetType().Name); }
        var second = await other;
        await Report($"H frozen 10 s inside the transaction, idle_in_transaction_session_timeout {limit}", run, id, $"frozen copy {first}, other copy {second} after {waited:F1} s");
        try { await tx.DisposeAsync(); } catch { }
    }

class Effect { public long Id { get; set; } public Guid MessageId { get; set; } }
class Ctx(DbContextOptions<Ctx> o) : DbContext(o)
{
    public DbSet<Effect> Effects => Set<Effect>();
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<Effect>(e => { e.ToTable("effects"); e.Property(x => x.Id).HasColumnName("id"); e.Property(x => x.MessageId).HasColumnName("message_id"); });
}
