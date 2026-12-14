using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenNexus.Modules.Contacts.Persistence;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexusApi.Tests.Infrastructure;
using Testcontainers.PostgreSql;
using Wolverine;
using Xunit.Abstractions;

namespace OpenNexusApi.Tests.Integration;

public sealed class MeasurementFixture : ApiFixture
{
    internal sealed class Capture : DbCommandInterceptor
    {
        public List<NpgsqlCommand>? Commands { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            Commands?.Add(((NpgsqlCommand)command).Clone());
            return ValueTask.FromResult(result);
        }
    }

    internal Capture Recorder { get; } = new();

    public MeasurementFixture() : base(new PostgreSqlBuilder("postgres:17-alpine")
        .WithTmpfsMount("/var/lib/postgresql/data"))
    {
        EnableOutboxWorker = false;
        ConfigureServices = services =>
        {
            services.ConfigureDbContext<CustomersDbContext>(o => o.AddInterceptors(Recorder));
            services.ConfigureDbContext<ContactsDbContext>(o => o.AddInterceptors(Recorder));
        };
    }
}

public sealed class NameSearchMeasurement(MeasurementFixture fixture, ITestOutputHelper output)
    : IClassFixture<MeasurementFixture>
{
    [Fact]
    public async Task Replay_authorized_page_with_and_without_counts()
    {
        var full = Environment.GetEnvironmentVariable("SEARCH_MEASURE") == "full";
        var tenant = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        using var client = fixture.Client(tenant, ["customers.read", "contacts.read"]);
        using var other = fixture.Client(foreign, ["customers.read", "contacts.read"]);
        await using var db = fixture.DbContext(tenant);
        await db.Database.OpenConnectionAsync();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        output.WriteLine($"PostgreSQL {connection.ServerVersion}");

        Task<SearchPage> Search(SearchQuery query) => NameSearchTests.InvokeSigned(fixture, client,
            sp => sp.GetRequiredService<IMessageBus>().InvokeAsync<SearchPage>(query));

        // Obtain genuine continuation tokens at ~90% of the UUID range before filling in both sides.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO contacts.contacts ("TenantId","Id","FirstName","LastName","IsActive","CustomFields","CreatedAt","UpdatedAt","Version")
            SELECT {tenant}, ('e6666666-0000-0000-0000-' || lpad(i::text,12,'0'))::uuid,
                   'Common','Rare',true,jsonb_build_object(),now(),now(),1 FROM generate_series(1,21) i
            """);
        var cases = new List<SearchQuery> { new("ForeignOnly") };
        foreach (var term in new[] { "Common", "Rare" })
        {
            var first = await Search(new(term));
            cases.Add(new(term));
            cases.Add(new(term, Cursor: Assert.IsType<string>(first.NextCursor)));
        }

        var start = 1;
        foreach (var size in full ? new[] { 10_000, 100_000 } : new[] { 1_000 })
        {
            await db.Database.ExecuteSqlRawAsync("SET statement_timeout = '30s'");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                WITH labels AS (
                    SELECT t, md5(i::text || suffix)::uuid id,
                        CASE WHEN t = {foreign} THEN 'ForeignOnly Common Rare'
                             WHEN i % 1000 = 0 THEN 'Common Rare'
                             WHEN i % 2 = 0 THEN 'Common' ELSE 'Neutral' END label
                    FROM generate_series({start},{size}) i
                    CROSS JOIN (VALUES ({tenant},'a'),({foreign},'b')) tenants(t,suffix)
                ), customers AS (
                    INSERT INTO customers.customers ("TenantId","Id","Name","Status","CustomFields","CreatedAt","UpdatedAt","Version")
                    SELECT t,id,label || ' ' || left(id::text,8),'Lead',jsonb_build_object(),now(),now(),1 FROM labels
                )
                INSERT INTO contacts.contacts ("TenantId","Id","FirstName","LastName","IsActive","CustomFields","CreatedAt","UpdatedAt","Version")
                SELECT t,id,label,left(id::text,8),true,jsonb_build_object(),now(),now(),1 FROM labels
                """);
            start = size + 1;
            await db.Database.ExecuteSqlRawAsync("ANALYZE customers.customers; ANALYZE contacts.contacts; SET statement_timeout = '5s'");
            foreach (var query in cases)
            {
                var commands = new List<NpgsqlCommand>();
                fixture.Recorder.Commands = commands;
                var page = await Search(query);
                fixture.Recorder.Commands = null;
                Assert.Equal(query.Term switch { "Common" => size + 21, "Rare" => size / 500 + 21, _ => 0 }, page.Total);
                Assert.Equal(2, commands.Count(IsCount));
                Assert.InRange(commands.Count, 3, 4);
                foreach (var command in commands)
                {
                    command.Transaction = null;
                    command.Connection = connection;
                    Assert.Contains("TenantId", command.CommandText);
                    if (!IsCount(command)) Assert.Contains("LIMIT", command.CommandText);
                }

                var navigation = query with { IncludeTotal = false };
                var reads = new List<NpgsqlCommand>();
                fixture.Recorder.Commands = reads;
                var result = await Search(navigation);
                fixture.Recorder.Commands = null;
                Assert.Null(result.Total);
                Assert.Equal(page.Items, result.Items);
                Assert.Equal(page.NextCursor != null, result.NextCursor != null);
                Assert.Equal(commands.Where(c => !IsCount(c)).Select(c => c.CommandText), reads.Select(c => c.CommandText));
                if (query.Cursor != null) Assert.Contains("contacts.contacts", Assert.Single(reads).CommandText);
                if (query is { Term: "Common", Cursor: null }) Assert.Contains("customers.customers", Assert.Single(reads).CommandText);
                foreach (var read in reads)
                {
                    Assert.DoesNotMatch(@"(?i)\bcount\s*\(", read.CommandText);
                    await read.DisposeAsync();
                }
                var samples = new[] { new List<double>(), new List<double>(), new List<double>(), new List<double>() };
                for (var round = 0; round <= (full ? 9 : 1); round++)
                foreach (var mode in round % 2 == 0 ? new[] { 0, 1, 2, 3 } : new[] { 3, 2, 1, 0 })
                {
                    var timer = Stopwatch.StartNew();
                    var ids = mode < 2 ? (await Search(mode == 0 ? query : navigation)).Items.Select(hit => hit.Id).ToList()
                        : await Replay(commands, mode == 2);
                    timer.Stop();
                    Assert.Equal(page.Items.Select(hit => hit.Id), ids.Take(20));
                    if (mode >= 2) Assert.Equal(page.NextCursor != null, ids.Count == 21);
                    if (round > 0) samples[mode].Add(timer.Elapsed.TotalMilliseconds);
                }
                output.WriteLine($"{size} {query.Term} deep={query.Cursor != null} total={page.Total} rows={page.Items.Count} " +
                    string.Join(" ", samples.Select(s => s.Order().ElementAt(s.Count / 2).ToString("F2"))));
                foreach (var command in commands)
                {
                    command.CommandText = "EXPLAIN (ANALYZE, BUFFERS, TIMING OFF, FORMAT JSON) " + command.CommandText;
                    using var plan = JsonDocument.Parse((string)(await command.ExecuteScalarAsync())!);
                    var root = plan.RootElement[0].GetProperty("Plan");
                    output.WriteLine($"{root.GetProperty("Node Type")} {root.GetProperty("Plans")[0].GetProperty("Node Type")} " +
                        $"blocks={root.GetProperty("Shared Hit Blocks").GetInt32() + root.GetProperty("Shared Read Blocks").GetInt32()}");
                    await command.DisposeAsync();
                }
            }
        }
    }

    private static bool IsCount(NpgsqlCommand command) => command.CommandText.StartsWith("SELECT count(", StringComparison.OrdinalIgnoreCase);

    private static async Task<List<Guid>> Replay(List<NpgsqlCommand> commands, bool count)
    {
        var ids = new List<Guid>();
        foreach (var command in commands)
        {
            if (IsCount(command))
            {
                if (count) await command.ExecuteScalarAsync();
                continue;
            }
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) ids.Add(reader.GetGuid(0));
        }
        return ids;
    }
}
