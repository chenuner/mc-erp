using System.ComponentModel.DataAnnotations;
using MC.Erp.Common.Files;
using MC.Erp.Features.Storage.Services;
using MC.Erp.Features.System.Entities;
using MC.Erp.Features.System.Services;
using MC.Erp.Features.VariationOrder.Entities;
using MC.Erp.Features.VariationOrder.Repositories;
using Microsoft.EntityFrameworkCore;
using VariationOrderEntity = MC.Erp.Features.VariationOrder.Entities.VariationOrder;

namespace MC.Erp.Features.VariationOrder.Services;

public sealed record CreateVariationOrderRequest(Guid SiteCategoryDictId, DateTimeOffset? EventAt,
    DateTimeOffset? BeforeAt, DateTimeOffset? AfterAt, Guid? BeforePhotoId, Guid? AfterPhotoId,
    [property: MaxLength(2000)] string? Remark, int? LaborDays);

public sealed record UpdateVariationOrderRequest(Guid Version, Guid SiteCategoryDictId, DateTimeOffset? EventAt,
    DateTimeOffset? BeforeAt, DateTimeOffset? AfterAt, Guid? BeforePhotoId, Guid? AfterPhotoId,
    [property: MaxLength(2000)] string? Remark, int? LaborDays);

public sealed record VariationOrderListItem(Guid Id, Guid Version, Guid SiteCategoryDictId,
    string SiteName, string SitePath, DateTime? EventAt, Guid? BeforePhotoId, Guid? AfterPhotoId,
    string? Remark, int? LaborDays, DateTime CreatedAt);

public sealed record VariationOrderDetail(Guid Id, Guid Version, Guid SiteCategoryDictId,
    string SiteName, string SitePath, DateTime? EventAt, DateTime? BeforeAt, DateTime? AfterAt,
    Guid? BeforePhotoId, Guid? AfterPhotoId, string? Remark, int? LaborDays, DateTime CreatedAt);

public sealed record VariationOrderExportItem(Guid Id, DateTime? EventAt, Guid? BeforePhotoId,
    Guid? AfterPhotoId, string? Remark, int? LaborDays, string SiteName, string SitePath);

public sealed record VariationOrderExport(Guid SiteCategoryDictId, string SiteName, string SitePath,
    List<VariationOrderExportItem> Items);

/// <summary>
/// 變更單據：地盤與照片都是選填/必填的字典引用，照片必須存在、屬變更單據分類、且不能同時被兩張單據使用。
/// 寫入前全部用程式檢查（資料庫沒有外鍵），查不到就 404，驗證失敗就 400。
/// </summary>
public sealed class VariationOrderService(VariationOrderRepository repo, FileService files,
    SysDictService dicts, ILogger<VariationOrderService> logger)
{
    private const string SiteGroup = "AccountingSiteCategory";
    private const string PhotoGroup = "AccountingVariationOrder";
    private const string BeforeLabel = "施工前照片";
    private const string AfterLabel = "施工後照片";

    public async Task<(List<VariationOrderListItem> Items, int Total)> ListAsync(VariationOrderFilter filter,
        int page, int pageSize, CancellationToken ct = default)
    {
        var (items, total) = await repo.ListAsync(filter, page, pageSize);
        var sites = await SiteMapAsync(ct);
        return (items.Select(item => ToListItem(item, sites)).ToList(), total);
    }

    public async Task<VariationOrderDetail> FindAsync(Guid id)
    {
        var row = await repo.FindDetailAsync(id) ?? throw new KeyNotFoundException("變更單據不存在");
        return ToDetail(row, await SiteMapAsync());
    }

    public async Task<VariationOrderDetail> CreateAsync(CreateVariationOrderRequest request)
    {
        await EnsureSiteAsync(request.SiteCategoryDictId);
        var beforePhotoId = await EnsurePhotoAsync(request.BeforePhotoId, BeforeLabel, Guid.Empty);
        var afterPhotoId = await EnsurePhotoAsync(request.AfterPhotoId, AfterLabel, Guid.Empty);

        var order = new VariationOrderEntity
        {
            SiteCategoryDictId = request.SiteCategoryDictId,
            EventAt = ToUtc(request.EventAt),
            BeforeAt = ToUtc(request.BeforeAt),
            AfterAt = ToUtc(request.AfterAt),
            BeforePhotoId = beforePhotoId,
            AfterPhotoId = afterPhotoId,
            Remark = NormalizeRemark(request.Remark),
            LaborDays = request.LaborDays
        };
        await repo.AddAsync(order);
        return await FindAsync(order.Id);
    }

    public async Task<VariationOrderDetail> UpdateAsync(Guid id, UpdateVariationOrderRequest request)
    {
        var order = await repo.FindTrackedAsync(id) ?? throw new KeyNotFoundException("變更單據不存在");
        // 版本不符代表別人先改了；交給全域篩選器轉 409，不覆蓋別人的修改
        if (order.Version != request.Version) throw new DbUpdateConcurrencyException();

        await EnsureSiteAsync(request.SiteCategoryDictId);
        var beforePhotoId = await EnsurePhotoAsync(request.BeforePhotoId, BeforeLabel, id);
        var afterPhotoId = await EnsurePhotoAsync(request.AfterPhotoId, AfterLabel, id);
        var oldBeforePhotoId = order.BeforePhotoId;
        var oldAfterPhotoId = order.AfterPhotoId;

        order.SiteCategoryDictId = request.SiteCategoryDictId;
        order.EventAt = ToUtc(request.EventAt);
        order.BeforeAt = ToUtc(request.BeforeAt);
        order.AfterAt = ToUtc(request.AfterAt);
        order.BeforePhotoId = beforePhotoId;
        order.AfterPhotoId = afterPhotoId;
        order.Remark = NormalizeRemark(request.Remark);
        order.LaborDays = request.LaborDays;
        await repo.SaveAsync(order);

        await CleanupPhotosAsync(oldBeforePhotoId, oldAfterPhotoId, order.BeforePhotoId, order.AfterPhotoId);
        return await FindAsync(order.Id);
    }

    public async Task DeleteAsync(Guid id)
    {
        var order = await repo.FindTrackedAsync(id) ?? throw new KeyNotFoundException("變更單據不存在");
        var beforePhotoId = order.BeforePhotoId;
        var afterPhotoId = order.AfterPhotoId;
        await repo.DeleteAsync(order);
        await CleanupPhotosAsync(beforePhotoId, afterPhotoId, null, null);
    }

    public async Task<VariationOrderExport> ExportAsync(Guid siteCategoryId, DateTime? startAt, DateTime? endAt)
    {
        var site = await EnsureSiteAsync(siteCategoryId);
        // 匯出與列表同一口徑：選上級地盤包含整棵子樹；不設筆數上限
        var siteIds = await dicts.SubtreeIdsAsync(siteCategoryId);
        var rows = await repo.ExportAsync(new VariationOrderFilter(siteIds, startAt, endAt));
        var sites = await SiteMapAsync();
        var items = rows.Select(row =>
        {
            var itemSite = SiteName(row.SiteCategoryDictId, sites);
            return new VariationOrderExportItem(row.Id, row.EventAt, row.BeforePhotoId, row.AfterPhotoId,
                row.Remark, row.LaborDays, itemSite.Name, itemSite.Path);
        }).ToList();
        var selected = SiteName(siteCategoryId, sites);
        return new VariationOrderExport(siteCategoryId, selected.Name, selected.Path, items);
    }

    private async Task<Dictionary<Guid, SysDict>> SiteMapAsync(CancellationToken ct = default) =>
        (await dicts.ListByGroupAsync(SiteGroup, ct)).ToDictionary(dict => dict.Id);

    private async Task<SysDict> EnsureSiteAsync(Guid id)
    {
        var site = await dicts.GetByIdAsync(id);
        if (site == null || site.GroupName != SiteGroup)
            throw new InvalidOperationException("請選擇有效地盤分類");
        return site;
    }

    private async Task<Guid?> EnsurePhotoAsync(Guid? fileId, string label, Guid excludeId)
    {
        if (fileId == null) return null;
        var file = await files.FindAsync(fileId.Value);
        if (file == null) throw new InvalidOperationException($"{label}不存在");
        if (file.TypeDict?.GroupName != PhotoGroup)
            throw new InvalidOperationException($"{label}須使用變更單據照片分類");
        if (file.SizeBytes > UploadLimits.ImageBytes)
            throw new InvalidOperationException($"{label}不可超過 {UploadLimits.ImageBytes / 1024 / 1024} MB");
        if (!file.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{label}必須是圖片");
        if (await repo.PhotoInUseAsync(fileId.Value, excludeId))
            throw new InvalidOperationException($"{label}已被其他變更單據使用");
        return fileId;
    }

    /// <summary>換掉或刪掉的照片不再被引用時才清；清失敗只記日誌，不回滾已完成的單據操作。</summary>
    private async Task CleanupPhotosAsync(Guid? oldBefore, Guid? oldAfter, Guid? newBefore, Guid? newAfter)
    {
        var candidates = new[] { oldBefore, oldAfter }
            .Where(id => id != null && id != newBefore && id != newAfter)
            .Select(id => id!.Value)
            .Distinct();
        foreach (var photoId in candidates)
        {
            try
            {
                await files.删除Async(photoId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "清理變更單據照片 {PhotoId} 失敗", photoId);
            }
        }
    }

    private static VariationOrderListItem ToListItem(VariationOrderRow row, Dictionary<Guid, SysDict> sites)
    {
        var site = SiteName(row.SiteCategoryDictId, sites);
        return new VariationOrderListItem(row.Id, row.Version, row.SiteCategoryDictId, site.Name, site.Path,
            row.EventAt, row.BeforePhotoId, row.AfterPhotoId, row.Remark, row.LaborDays, row.CreatedAt);
    }

    private static VariationOrderDetail ToDetail(VariationOrderDetailRow row, Dictionary<Guid, SysDict> sites)
    {
        var site = SiteName(row.SiteCategoryDictId, sites);
        return new VariationOrderDetail(row.Id, row.Version, row.SiteCategoryDictId, site.Name, site.Path,
            row.EventAt, row.BeforeAt, row.AfterAt, row.BeforePhotoId, row.AfterPhotoId,
            row.Remark, row.LaborDays, row.CreatedAt);
    }

    private static (string Name, string Path) SiteName(Guid id, Dictionary<Guid, SysDict> sites)
    {
        if (!sites.TryGetValue(id, out var site)) return (string.Empty, string.Empty);
        var labels = new List<string>();
        var seen = new HashSet<Guid>();
        var current = site;
        while (current != null && seen.Add(current.Id))
        {
            labels.Add(current.Label);
            current = current.ParentId.HasValue && sites.TryGetValue(current.ParentId.Value, out var parent)
                ? parent
                : null;
        }
        labels.Reverse();
        return (site.Label, string.Join(" / ", labels));
    }

    private static DateTime? ToUtc(DateTimeOffset? value) => value?.UtcDateTime;

    private static string? NormalizeRemark(string? remark) =>
        string.IsNullOrWhiteSpace(remark) ? null : remark.Trim();
}
