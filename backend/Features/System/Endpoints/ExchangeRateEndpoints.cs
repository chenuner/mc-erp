using MC.Erp.Features.System.Services;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MC.Erp.Features.System.Endpoints;

public static class ExchangeRateEndpoints
{
    public static void MapExchangeRateEndpoints(this IEndpointRouteBuilder group)
    {
        group.MapGet("/exchange-rates", ListAsync).RequireAuthorization("admin");
        group.MapPost("/exchange-rates/sync", SyncAsync).RequireAuthorization("admin");
        group.MapPost("/exchange-rates/backfill", BackfillAsync).RequireAuthorization("admin");
    }

    private static async Task<Ok<BackfillHkdResult>> BackfillAsync(BackfillReceiptHkdRequest request,
        ExchangeRateService service, CancellationToken cancellationToken)
        => TypedResults.Ok(await service.BackfillAsync(request.From, request.To, cancellationToken));

    private static async Task<Ok<SyncExchangeRatesResult>> SyncAsync(SyncExchangeRatesRequest request,
        ExchangeRateService service, CancellationToken cancellationToken)
        => TypedResults.Ok(await service.SyncAsync(request.From, request.To, cancellationToken));

    private static async Task<Ok<ExchangeRateListResponse>> ListAsync(DateOnly? from, DateOnly? to, string? currency,
        ExchangeRateService service, CancellationToken cancellationToken)
        => TypedResults.Ok(await service.ListAsync(from, to, currency, cancellationToken));
}

public sealed record SyncExchangeRatesRequest(DateOnly From, DateOnly To);

public sealed record BackfillReceiptHkdRequest(DateOnly? From = null, DateOnly? To = null);
