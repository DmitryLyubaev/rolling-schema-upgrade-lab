using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Npgsql;
using Testcontainers.PostgreSql;

public sealed class UpgradeTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CandidateBackfillPassesButTheNextV1WriteFails()
    {
        var result = await ProbeV1Writer("candidate");
        Assert.Equal(2L, result.InitialRows);
        Assert.Equal(0L, result.NullsBeforeWrite);
        Assert.Equal(500, result.HttpStatus);
        Assert.Equal(PostgresErrorCodes.NotNullViolation, result.SqlState);
        Assert.Equal("dispatch_method", result.Column);
        Assert.False(result.Inserted);
    }

    [Fact]
    public async Task GateRequiresV1Write()
    {
        var plan = Environment.GetEnvironmentVariable("LAB_GATE_MIGRATION") ?? "expand";
        var result = await ProbeV1Writer(plan);
        if (Environment.GetEnvironmentVariable("LAB_GATE_RESULT") is { Length: > 0 } path)
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(result, JsonSerializerOptions.Web), Cancellation);

        Assert.True(result.HttpStatus == 201 && result.Inserted,
            $"V1 write gate blocked {plan}. Expected HTTP 201 and a saved row, got HTTP {result.HttpStatus}, " +
            $"PostgreSQL {result.SqlState ?? "unavailable"} on {result.Column ?? "unavailable"}, inserted={result.Inserted}. " +
            $"Before the write: rows={result.InitialRows}, missing dispatch methods={result.NullsBeforeWrite}.");
    }

    [Fact]
    public async Task StagedRolloutPreservesOrdersThroughRollbackAndFinalEnforcement()
    {
        var database = await postgres.Baseline();
        Assert.Equal(2L, await database.Count("SELECT count(*) FROM orders"));
        await using (var v1 = await LabApi.Start(database, "v1"))
        {
            await ExpectCreated(v1.Client, "before-expand");
            await ExpectOrder(v1.Client, "before-expand");
            await database.Apply("migrations/002-expand.sql");
            await using (var v2 = await LabApi.Start(database, "v2"))
            {
                using var missingDispatch = await Write(v2.Client, "missing-v2-dispatch");
                Assert.Equal(HttpStatusCode.BadRequest, missingDispatch.StatusCode);
                await ExpectCreated(v1.Client, "v1-window");
                await ExpectCreated(v2.Client, "v2-window", "express");
                await ExpectOrder(v2.Client, "seed-001", "standard", "PACK-01");
                await ExpectOrder(v2.Client, "v1-window", "standard");
                await ExpectOrder(v1.Client, "v2-window");
            }

            // Stop V2 and send writes through V1 while keeping the expanded schema.
            await ExpectCreated(v1.Client, "v1-rollback");
            await ExpectOrder(v1.Client, "v2-window");
            Assert.Equal(6L, await database.Count("SELECT count(*) FROM orders"));
            Assert.Equal(5L, await database.Count("SELECT count(*) FROM orders WHERE dispatch_method IS NULL"));
        }

        await using var restoredV2 = await LabApi.Start(database, "v2");
        await ExpectPreservedOrders(restoredV2.Client);

        // V1 has been retired before the final migration.
        await database.Apply("migrations/003-contract.sql");
        Assert.Equal(0L, await database.Count("SELECT count(*) FROM orders WHERE dispatch_method IS NULL"));
        var oldStyleWrite = await Assert.ThrowsAsync<PostgresException>(() =>
            database.Execute("INSERT INTO orders (id, sku) VALUES ('rejected-old-write', 'PACK-03')"));
        Assert.Equal(PostgresErrorCodes.NotNullViolation, oldStyleWrite.SqlState);
        Assert.Equal("dispatch_method", oldStyleWrite.ColumnName);
        await ExpectPreservedOrders(restoredV2.Client);
        await ExpectCreated(restoredV2.Client, "v2-final", "express");
        await ExpectOrder(restoredV2.Client, "v2-final", "express");
        Assert.Equal(7L, await database.Count("SELECT count(*) FROM orders"));
    }

    private async Task<GateResult> ProbeV1Writer(string plan)
    {
        var file = plan switch
        {
            "candidate" => "candidates/immediate-required.sql",
            "expand" => "migrations/002-expand.sql",
            _ => throw new InvalidOperationException("Choose candidate or expand for LAB_GATE_MIGRATION.")
        };
        var database = await postgres.Baseline();
        await database.Apply(file);
        var initialRows = await database.Count("SELECT count(*) FROM orders");
        var nulls = await database.Count("SELECT count(*) FROM orders WHERE dispatch_method IS NULL");
        await using var v1 = await LabApi.Start(database, "v1");
        using var response = await Write(v1.Client, "previous-writer");
        var problem = !response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "application/json"
            ? await response.Content.ReadFromJsonAsync<WriteProblem>(Cancellation)
            : null;
        var inserted = await database.Count("SELECT count(*) FROM orders WHERE id = 'previous-writer'") == 1;
        return new GateResult(plan, initialRows, nulls, (int)response.StatusCode, problem?.SqlState, problem?.Column, inserted);
    }

    private static async Task ExpectPreservedOrders(HttpClient client)
    {
        await ExpectOrder(client, "seed-001", "standard", "PACK-01");
        await ExpectOrder(client, "seed-002", "standard", "PACK-02");
        await ExpectOrder(client, "before-expand", "standard");
        await ExpectOrder(client, "v1-window", "standard");
        await ExpectOrder(client, "v1-rollback", "standard");
        await ExpectOrder(client, "v2-window", "express");
    }

    private static Task<HttpResponseMessage> Write(HttpClient client, string id, string? dispatch = null) =>
        dispatch is null
            ? client.PostAsJsonAsync("/orders", new { id, sku = "PACK-03" }, Cancellation)
            : client.PostAsJsonAsync("/orders", new { id, sku = "PACK-03", dispatchMethod = dispatch }, Cancellation);

    private static async Task ExpectCreated(HttpClient client, string id, string? dispatch = null)
    {
        using var response = await Write(client, id, dispatch);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"/orders/{id}", response.Headers.Location?.OriginalString);
    }

    private static async Task ExpectOrder(HttpClient client, string id, string? dispatch = null, string sku = "PACK-03")
    {
        using var response = await client.GetAsync($"/orders/{id}", Cancellation);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await response.Content.ReadFromJsonAsync<JsonDocument>(Cancellation);
        var row = json!.RootElement;
        Assert.Equal(id, row.GetProperty("id").GetString());
        Assert.Equal(sku, row.GetProperty("sku").GetString());
        if (dispatch is null) Assert.False(row.TryGetProperty("dispatchMethod", out _));
        else Assert.Equal(dispatch, row.GetProperty("dispatchMethod").GetString());
    }

    private sealed record WriteProblem(string? SqlState, string? Column);
    private sealed record GateResult(string Plan, long InitialRows, long NullsBeforeWrite,
        int HttpStatus, string? SqlState, string? Column, bool Inserted);

    private sealed class LabApi(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;

        public static async Task<LabApi> Start(LabDatabase database, string version)
        {
            var app = OrderApplication.Build(["--urls", "http://127.0.0.1:0", "--Lab:Version", version,
                "--ConnectionStrings:Orders", database.ConnectionString, "--Logging:LogLevel:Default", "Warning"]);
            await app.StartAsync(Cancellation);
            return new LabApi(app, new HttpClient { BaseAddress = new Uri(app.Urls.Single()) });
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder("postgres:17-bookworm")
        .WithDatabase("rollout_lab")
        .WithUsername("rollout_lab")
        .WithPassword("local-fixture-password")
        .Build();

    public async ValueTask InitializeAsync() => await container.StartAsync(TestContext.Current.CancellationToken);
    public ValueTask DisposeAsync() => container.DisposeAsync();

    internal async Task<LabDatabase> Baseline()
    {
        var schema = $"lab_{Guid.NewGuid():N}";
        var database = new LabDatabase(new NpgsqlConnectionStringBuilder(container.GetConnectionString())
            { SearchPath = schema }.ConnectionString);
        // The identifier is composed only of a constant and GUID hex digits.
        await database.Execute($"CREATE SCHEMA {schema}");
        await database.Apply("migrations/001-baseline.sql");
        await database.Apply("fixtures/orders.sql");
        return database;
    }
}

internal sealed record LabDatabase(string ConnectionString)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async Task Apply(string path) =>
        await Execute(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, path), Cancellation));

    public async Task Execute(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Cancellation);
    }

    public async Task<long> Count(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Cancellation))!;
    }
}
