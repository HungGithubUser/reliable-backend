#:package Npgsql@10.0.4
#:property PublishAot=false
// Test behind https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#processed-messages
// Two copies of one message, released together by a barrier, at each isolation level.
// "refund" = a row written on its own connection at the moment of the call: it stays whatever the consumer's transaction does.
// Use an empty test database, the tables are dropped and created again: PG='Host=...;Username=...;Password=...;Database=...' dotnet run idempotent-consumer-isolation-test.cs
using System.Data;
using Npgsql;
await using var db = NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("PG")!);
async Task X(string sql, params object[] a) { await using var c = db.CreateCommand(sql); foreach (var x in a) c.Parameters.Add(new() { Value = x }); await c.ExecuteNonQueryAsync(); }
async Task<long> N(string sql, Guid id) { await using var c = db.CreateCommand(sql); c.Parameters.Add(new() { Value = id }); return (long)(await c.ExecuteScalarAsync())!; }
await X("drop table if exists processed_messages, effects, refunds; create table processed_messages (consumer text not null, message_id uuid not null, processed_at timestamptz not null default now(), primary key (consumer, message_id)); create table effects (message_id uuid not null); create table refunds (message_id uuid not null)");
async Task<int> Q(NpgsqlConnection c, NpgsqlTransaction t, string sql, params object[] a) { await using var q = new NpgsqlCommand(sql, c, t); foreach (var x in a) q.Parameters.Add(new() { Value = x }); return await q.ExecuteNonQueryAsync(); }
async Task<string> Copy(string how, IsolationLevel iso, Guid id, int ms, Barrier? gate)
{
    try
    {
        await using var c = await db.OpenConnectionAsync(); await using var t = await c.BeginTransactionAsync(iso);
        if (gate != null) await Task.Run(gate.SignalAndWait);
        if (how == "insert") { if (await Q(c, t, "insert into processed_messages (consumer, message_id) values ('refunds', $1) on conflict do nothing", id) == 0) return "skipped"; }
        else { await using var q = new NpgsqlCommand("select 1 from processed_messages where consumer = 'refunds' and message_id = $1", c, t) { Parameters = { new() { Value = id } } }; if (await q.ExecuteScalarAsync() is not null) return "skipped"; }
        await X("insert into refunds values ($1)", id);   // the call to the other system
        if (ms > 0) await Task.Delay(ms);
        await Q(c, t, "insert into effects values ($1)", id);
        if (how == "select")
        {
            try { await Q(c, t, "insert into processed_messages (consumer, message_id) values ('refunds', $1)", id); }
            catch (PostgresException e) { return $"{e.SqlState} at the insert"; }
        }
        try { await t.CommitAsync(); } catch (PostgresException e) { return $"{e.SqlState} at the commit"; }
        return "applied";
    }
    catch (PostgresException e) { return $"{e.SqlState} transient={e.IsTransient}"; }
}
await using (var c = db.CreateCommand("select version()")) Console.WriteLine(await c.ExecuteScalarAsync());
foreach (var iso in new[] { IsolationLevel.ReadCommitted, IsolationLevel.RepeatableRead, IsolationLevel.Serializable })
foreach (var how in new[] { "select", "insert" })
foreach (var ms in new[] { 500, 20, 0 })
{
    int runs = ms == 500 ? 10 : 200; var tally = new SortedDictionary<string, int>();
    for (var r = 0; r < runs; r++)
    {
        var id = Guid.NewGuid(); using var gate = new Barrier(2);
        var o = await Task.WhenAll(Copy(how, iso, id, ms, gate), Copy(how, iso, id, ms, gate));
        var again = o.Any(x => x.Contains("transient") || x.Contains("at the")) ? " | failed copy again: " + await Copy(how, iso, id, 0, null) : "";
        var k = $"refunds {await N("select count(*) from refunds where message_id = $1", id)}, changes {await N("select count(*) from effects where message_id = $1", id)}, copies: {string.Join(" + ", o.Order())}{again}";
        tally[k] = tally.GetValueOrDefault(k) + 1;
    }
    foreach (var (k, v) in tally) Console.WriteLine($"{iso} | {how} first | handler {ms} ms | {v} of {runs}: {k}");
}
