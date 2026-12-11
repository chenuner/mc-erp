using MC.Erp.Common;
using MC.Erp.Common.Errors;
using MC.Erp.Features.System.Services;
using MC.Erp.Features.VariationOrder.Repositories;
using MC.Erp.Features.VariationOrder.Services;

namespace MC.Erp.Features.VariationOrder.Endpoints;

public static class VariationOrderEndpoints
{
    public static void MapVariationOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/variation-orders").WithTags("VariationOrder")
            .RequireAuthorization("admin").AddEndpointFilter<ExceptionProblemFilter>();

        group.MapGet("", async (Guid? siteCategoryId, DateTimeOffset? startAt, DateTimeOffset? endAt,
            int? page, int? pageSize, VariationOrderService service, SysDictService dicts) =>
        {
            // 地盤可空：null = 全部地盤；選上級地盤要連下級一起查；日期只給一側時，未填事發時間的單據自然不在結果內
            var siteIds = siteCategoryId == null ? null : await dicts.SubtreeIdsAsync(siteCategoryId.Value);
            var filter = new VariationOrderFilter(siteIds, startAt?.UtcDateTime, endAt?.UtcDateTime);
            var (currentPage, size) = Pagination.Normalize(page, pageSize);
            var (items, total) = await service.ListAsync(filter, currentPage, size);
            return TypedResults.Ok(new PagedResult<VariationOrderListItem>(items, total, currentPage, size));
        });

        group.MapGet("/for-export", async (Guid siteCategoryId, DateTimeOffset? startAt, DateTimeOffset? endAt,
            VariationOrderService service) =>
            TypedResults.Ok(await service.ExportAsync(siteCategoryId, startAt?.UtcDateTime, endAt?.UtcDateTime)));

        group.MapGet("/{id:guid}", async (Guid id, VariationOrderService service) =>
            TypedResults.Ok(await service.FindAsync(id)));

        group.MapPost("", async (CreateVariationOrderRequest request, VariationOrderService service) =>
        {
            var created = await service.CreateAsync(request);
            return TypedResults.Created($"/api/variation-orders/{created.Id}", created);
        });

        group.MapPut("/{id:guid}", async (Guid id, UpdateVariationOrderRequest request,
            VariationOrderService service) =>
            TypedResults.Ok(await service.UpdateAsync(id, request)));

        group.MapDelete("/{id:guid}", async (Guid id, VariationOrderService service) =>
        {
            await service.DeleteAsync(id);
            return TypedResults.NoContent();
        });
    }
}
