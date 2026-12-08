using System.Text.Json.Serialization;
using Npgsql;

internal sealed record Order(string Id, string Sku,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DispatchMethod);

internal sealed class OrderStore(NpgsqlDataSource dataSource)
{
    public async Task Insert(Order order, CancellationToken cancellation)
    {
        // V1 continues to use the original insert, which omits dispatch_method.
        var sql = order.DispatchMethod is null
            ? "INSERT INTO orders (id, sku) VALUES ($1, $2)"
            : "INSERT INTO orders (id, sku, dispatch_method) VALUES ($1, $2, $3)";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter { Value = order.Id });
        command.Parameters.Add(new NpgsqlParameter { Value = order.Sku });
        if (order.DispatchMethod is not null)
            command.Parameters.Add(new NpgsqlParameter { Value = order.DispatchMethod });
        await command.ExecuteNonQueryAsync(cancellation);
    }

    public async Task<Order?> Read(string id, bool usesDispatch, CancellationToken cancellation)
    {
        const string fallback = "standard";
        var sql = usesDispatch
            ? "SELECT id, sku, dispatch_method FROM orders WHERE id = $1"
            : "SELECT id, sku FROM orders WHERE id = $1";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter { Value = id });
        await using var row = await command.ExecuteReaderAsync(cancellation);
        if (!await row.ReadAsync(cancellation)) return null;

        string? dispatch = null;
        if (usesDispatch)
            dispatch = row.IsDBNull(2) ? fallback : row.GetString(2);
        return new Order(row.GetString(0), row.GetString(1), dispatch);
    }
}
