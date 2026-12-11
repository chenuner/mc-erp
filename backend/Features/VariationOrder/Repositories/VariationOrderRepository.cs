using MC.Erp.Data;
using MC.Erp.Features.VariationOrder.Entities;
using Microsoft.EntityFrameworkCore;
using VariationOrderEntity = MC.Erp.Features.VariationOrder.Entities.VariationOrder;

namespace MC.Erp.Features.VariationOrder.Repositories;

/// <summary>
/// 變更單據篩選；地盤欄位是「自己 + 整棵子樹」的 id 清單（Endpoint 先擴張），null = 不篩。
/// 日期範圍以事發時間為準：只給一側時，EventAt 為 null 的單據自然被排除。
/// </summary>
public sealed record VariationOrderFilter(List<Guid>? SiteCategoryDictIds = null,
    DateTime? StartAt = null, DateTime? EndAt = null);

/// <summary>列表一行；地盤名稱與路徑由 Service 依字典補上。</summary>
public sealed record VariationOrderRow(Guid Id, Guid Version, Guid SiteCategoryDictId, DateTime? EventAt,
    Guid? BeforePhotoId, Guid? AfterPhotoId, string? Remark, int? LaborDays, DateTime CreatedAt);

/// <summary>詳情多保留施工前/後時間戳。</summary>
public sealed record VariationOrderDetailRow(Guid Id, Guid Version, Guid SiteCategoryDictId, DateTime? EventAt,
    DateTime? BeforeAt, DateTime? AfterAt, Guid? BeforePhotoId, Guid? AfterPhotoId,
    string? Remark, int? LaborDays, DateTime CreatedAt);

public sealed class VariationOrderRepository(ErpDbContext db, IHttpContextAccessor context)
{
    private CancellationToken Token => context.HttpContext?.RequestAborted ?? default;

    private IQueryable<VariationOrderEntity> Filtered(VariationOrderFilter filter) => db.VariationOrders
        .AsNoTracking()
        .Where(order => filter.SiteCategoryDictIds == null
            || filter.SiteCategoryDictIds.Contains(order.SiteCategoryDictId))
        .Where(order => filter.StartAt == null || order.EventAt >= filter.StartAt)
        .Where(order => filter.EndAt == null || order.EventAt < filter.EndAt);

    public async Task<(List<VariationOrderRow> Items, int Total)> ListAsync(VariationOrderFilter filter,
        int page, int pageSize)
    {
        if (filter.StartAt.HasValue && filter.EndAt.HasValue && filter.StartAt > filter.EndAt)
            return ([], 0);

        var query = Filtered(filter);
        var total = await query.CountAsync(Token);
        var items = await query
            // 有日期的按事發時間新到舊；未填日期的固定排在最後，不跟有日期的混在一起
            .OrderBy(order => order.EventAt == null)
            .ThenByDescending(order => order.EventAt)
            .ThenByDescending(order => order.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(order => new VariationOrderRow(order.Id, order.Version, order.SiteCategoryDictId,
                order.EventAt, order.BeforePhotoId, order.AfterPhotoId, order.Remark, order.LaborDays, order.CreatedAt))
            .ToListAsync(Token);
        return (items, total);
    }

    /// <summary>匯出不分頁、不設上限；時間排序正序，報告從舊到新。</summary>
    public Task<List<VariationOrderRow>> ExportAsync(VariationOrderFilter filter) => Filtered(filter)
        .OrderBy(order => order.EventAt == null)
        .ThenBy(order => order.EventAt)
        .ThenBy(order => order.CreatedAt)
        .Select(order => new VariationOrderRow(order.Id, order.Version, order.SiteCategoryDictId,
            order.EventAt, order.BeforePhotoId, order.AfterPhotoId, order.Remark, order.LaborDays, order.CreatedAt))
        .ToListAsync(Token);

    public Task<VariationOrderDetailRow?> FindDetailAsync(Guid id) => db.VariationOrders
        .AsNoTracking()
        .Where(order => order.Id == id)
        .Select(order => new VariationOrderDetailRow(order.Id, order.Version, order.SiteCategoryDictId,
            order.EventAt, order.BeforeAt, order.AfterAt, order.BeforePhotoId, order.AfterPhotoId,
            order.Remark, order.LaborDays, order.CreatedAt))
        .FirstOrDefaultAsync(Token);

    public Task<VariationOrderEntity?> FindTrackedAsync(Guid id) =>
        db.VariationOrders.FirstOrDefaultAsync(order => order.Id == id, Token);

    public async Task AddAsync(VariationOrderEntity order)
    {
        db.VariationOrders.Add(order);
        try
        {
            await SaveAsync(order);
        }
        catch
        {
            // 儲存失敗時把實體從追蹤器移除，避免同一個 DbContext 之後還帶著半成品
            db.Entry(order).State = EntityState.Detached;
            throw;
        }
    }

    public async Task DeleteAsync(VariationOrderEntity order)
    {
        db.VariationOrders.Remove(order);
        try
        {
            await db.SaveChangesAsync(Token);
        }
        catch
        {
            db.Entry(order).State = EntityState.Detached;
            throw;
        }
    }

    /// <summary>更新成功就換一個 Version，讓其他拿舊版本的編輯得到 409。</summary>
    public async Task SaveAsync(VariationOrderEntity order)
    {
        order.Version = Guid.NewGuid();
        order.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(Token);
    }

    public Task<bool> PhotoInUseAsync(Guid fileId, Guid excludeId) => db.VariationOrders
        .AnyAsync(order => order.Id != excludeId
            && (order.BeforePhotoId == fileId || order.AfterPhotoId == fileId), Token);
}
