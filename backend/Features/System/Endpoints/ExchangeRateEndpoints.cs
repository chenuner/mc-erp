using MC.Erp.Features.System.Services;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MC.Erp.Features.System.Endpoints;

public static class ExchangeRateEndpoints
{
    public static void MapExchangeRateEndpoints(this IEndpointRouteBuilder group)
    {
        group.MapGet("/exchange-rates", ListAsync).RequireAuthorization("admin");
    }

    private static async Task<Ok<ExchangeRateListResponse>> ListAsync(DateOnly? from, DateOnly? to, string? currency,
        ExchangeRateService service, CancellationToken cancellationToken)
        => TypedResults.Ok(await service.ListAsync(from, to, currency, cancellationToken));
}
