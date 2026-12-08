using System.Text.RegularExpressions;
using Npgsql;

await OrderApplication.Build(args).RunAsync();

public static class OrderApplication
{
    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var version = builder.Configuration["Lab:Version"] ?? "v1";
        if (version is not ("v1" or "v2"))
            throw new InvalidOperationException("Lab:Version must be v1 or v2.");

        var connection = builder.Configuration.GetConnectionString("Orders")
            ?? throw new InvalidOperationException("Configure the lab PostgreSQL connection string.");
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
        builder.Services.AddSingleton<OrderStore>();
        var app = builder.Build();
        var usesDispatch = version == "v2";

        app.MapPost("/orders", async (OrderRequest request, OrderStore store, CancellationToken cancellation) =>
        {
            if (!ValidId(request.Id) || string.IsNullOrWhiteSpace(request.Sku) || request.Sku.Length > 30)
                return Results.BadRequest(new { error = "invalid_order" });
            if (usesDispatch && request.DispatchMethod is not ("standard" or "express"))
                return Results.BadRequest(new { error = "dispatch_method_required", allowed = new[] { "standard", "express" } });

            var order = new Order(request.Id!, request.Sku, usesDispatch ? request.DispatchMethod : null);
            try
            {
                await store.Insert(order, cancellation);
                return Results.Created($"/orders/{order.Id}", order);
            }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.NotNullViolation &&
                                                    error.ColumnName == "dispatch_method")
            {
                return Results.Json(new { error = "database_rejected_order", error.SqlState, column = error.ColumnName },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Results.Conflict(new { error = "order_already_exists" });
            }
        });

        app.MapGet("/orders/{id}", async (string id, OrderStore store, CancellationToken cancellation) =>
        {
            var order = await store.Read(id, usesDispatch, cancellation);
            return order is null ? Results.NotFound() : Results.Ok(order);
        });

        return app;
    }

    private static bool ValidId(string? id) =>
        id is not null && Regex.IsMatch(id, @"\A[a-z0-9][a-z0-9-]{0,47}\z", RegexOptions.CultureInvariant);

    private sealed record OrderRequest(string? Id, string? Sku, string? DispatchMethod);
}
