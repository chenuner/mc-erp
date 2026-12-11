# 變更單據（Variation Order）Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use subagent-driven-development (recommended) or executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 新增 Admin-only 的「變更單據」模組：菜單與「會計收據」同級，支援 Before/After 照片、備註、事件時間、地盤、工數，並用瀏覽器列印成與 `D:\Menu\铭成\HKU-VO-01(1).pdf` 對齊的 A4 PDF。

**Architecture:** 後端新增獨立 `Features/VariationOrder`（Entity / Repository / Service / Endpoints），表 `accounting_variation_orders`，照片沿用 Storage 的 `FileItem` 與 `AccountingVariationOrder` 字典分組；前端新增列表頁、表單、上傳元件、匯出對話框與獨立列印路由。PDF 不引入任何庫，用瀏覽器列印／另存。

**Tech Stack:** .NET 10 / C# 14 / Minimal API / EF Core / PostgreSQL 16；Vue 3 / TypeScript / Vite / Element Plus；瀏覽器列印。

**Spec:** [2026-12-11-variation-order-design.md](../specs/2026-12-11-variation-order-design.md)

## Global Constraints

- 不引入 `specs/tech-stack.md` 未列的依賴；**不引入 PDF 庫**（QuestPDF / iText / pdf-lib / jsPDF / html2canvas 等）。
- 資料庫**不建 FOREIGN KEY**；EF 導航照用，migration 產生 FK 後用 raw SQL 全部 drop。
- 只有 Admin：菜單隱藏（非 Admin）、API `RequireAuthorization("admin")`、`AccountingVariationOrder` 照片的 storage 上傳／列表／下載也 Admin-only。
- `SiteCategoryDictId` 必填；`EventAt` / `BeforeAt` / `AfterAt` / `BeforePhotoId` / `AfterPhotoId` / `Remark` / `LaborDays` 全部可空。
- `Remark` 最多 2000 字，空白存 `null`；`LaborDays` 不設範圍，前端 `min=0`，PDF 顯示「所需 N 工」，末頁合計。
- 匯出**不設筆數上限**；0 條回 200 空列表；`startAt` 含、`endAt` 不含；只給一側就只過濾該側；`startAt > endAt` 回空。
- 時間：資料庫存 UTC；前端與 PDF 顯示本地（Asia/Hong_Kong）。API 輸入用 `DateTimeOffset?`，實體用 `DateTime?`（`.UtcDateTime`）。
- 每頁 2 行；最後一頁 2 行時額外一頁簽名頁；1 行時同頁放合計／簽名；0 行不列印。
- **不要 git commit**：使用者明確要求「不要提交代码」（m00469）。所有任務以「回報變更檔案」結束，不執行 `git add` / `git commit`。設計文檔也是未跟蹤狀態。
- 三個 Checks 共用 Release 輸出，**不可並行**。

## Review Focus

1. **照片替換／刪除時誤刪共用檔**：舊 `FileItem` 保存成功後才軟刪；若仍被其他記錄引用（或同一張圖被 Before/After 共用）不得刪。Task 3 的整合檢查釘住。
2. **`EventAt = null` 的日期語義**：無日期範圍要包含 null；只給一側要排除 null；排序 null 最後。Task 3 的整合檢查釘住。
3. **併發版本**：`Version` 過期更新必須 409，不能覆蓋別人。Task 3 的整合檢查釘住。
4. **非 Admin 繞過 storage**：直接打 `/api/storage/files?type=<AccountingVariationOrder>` 上傳、下載都要 403；列表是 200 但過濾掉 VO 照片（和 Accounting 現況一致）。Task 2 / Task 3 的檢查釘住。
5. **瀏覽器列印分頁**：2 行／頁、簽名頁、每頁信頭、續頁不重複表頭、圖片不爆版。Task 4 的純函數檢查 + Task 7 的手動列印清單釘住。

---

### Task 1: 資料模型、字典、Migration

**Files:**
- Create: `backend/Features/VariationOrder/Entities/VariationOrder.cs`
- Modify: `backend/Data/ErpDbContext.cs`（加 `DbSet` 與 `OnModelCreating` 設定）
- Modify: `backend/Common/SeedData.cs`（加字典分組與 `photo` 項）
- Create: `backend/Migrations/<timestamp>_AddVariationOrders.cs`（`dotnet ef` 產生，再手動補 drop FK）
- Modify: `tests/Accounting.Checks/IntegrationChecks.cs`（表存在、無 FK、字典 seed）

**Interfaces:**
- Consumes: `MC.Erp.Common.Domain.AuditableEntity`、`MC.Erp.Features.System.Entities.SysDict`、`MC.Erp.Features.Storage.Entities.FileItem`、`ErpDbContext`。
- Produces: `VariationOrder` 實體；`ErpDbContext.VariationOrders`；表 `accounting_variation_orders`；字典 `AccountingVariationOrder/photo`。

- [ ] **Step 1: 先寫整合檢查（會失敗）**

在 `tests/Accounting.Checks/IntegrationChecks.cs` 的 accounting 檢查段落之後、Worker 登錄之前，加入：

```csharp
await using (var schema = new NpgsqlConnection(isolatedConnection))
{
    await schema.OpenAsync();
    await using var table = new NpgsqlCommand(
        "SELECT count(*) FROM information_schema.tables WHERE table_name = 'accounting_variation_orders'", schema);
    Check(Convert.ToInt64(await table.ExecuteScalarAsync()) == 1, "variation order table exists");
    await using var foreignKeys = new NpgsqlCommand(
        "SELECT count(*) FROM pg_constraint WHERE conrelid = 'accounting_variation_orders'::regclass AND contype = 'f'", schema);
    Check(Convert.ToInt64(await foreignKeys.ExecuteScalarAsync()) == 0, "variation order table has no foreign keys");
}
var variationDictionary = await Get("system/dicts/group/AccountingVariationOrder");
Check(variationDictionary.EnumerateArray().Any(dict =>
    dict.GetProperty("value").GetString() == "photo"), "variation photo dictionary seeded");
```

- [ ] **Step 2: 跑整合檢查，確認失敗**

Run: `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release -- --integration`
Expected: FAIL，訊息包含 `variation order table exists` 或 `relation "accounting_variation_orders" does not exist`。

- [ ] **Step 3: 建 Entity**

`backend/Features/VariationOrder/Entities/VariationOrder.cs`：

```csharp
using MC.Erp.Common.Domain;
using MC.Erp.Features.Storage.Entities;
using MC.Erp.Features.System.Entities;

namespace MC.Erp.Features.VariationOrder.Entities;

public sealed class VariationOrder : AuditableEntity
{
    public Guid SiteCategoryDictId { get; set; }
    public SysDict? SiteCategoryDict { get; set; }
    public DateTime? EventAt { get; set; }
    public DateTime? BeforeAt { get; set; }
    public DateTime? AfterAt { get; set; }
    public Guid? BeforePhotoId { get; set; }
    public FileItem? BeforePhoto { get; set; }
    public Guid? AfterPhotoId { get; set; }
    public FileItem? AfterPhoto { get; set; }
    public string? Remark { get; set; }
    public int? LaborDays { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
}
```

- [ ] **Step 4: 接 DbContext**

`backend/Data/ErpDbContext.cs` 加 `using MC.Erp.Features.VariationOrder.Entities;`、`public DbSet<VariationOrder> VariationOrders => Set<VariationOrder>();`，並在 `OnModelCreating` 加：

```csharp
modelBuilder.Entity<VariationOrder>(entity =>
{
    entity.ToTable("accounting_variation_orders");
    entity.Property(order => order.Remark).HasMaxLength(2000);
    entity.Property(order => order.Version).IsConcurrencyToken();
    entity.HasIndex(order => new { order.SiteCategoryDictId, order.EventAt });
    entity.HasIndex(order => order.BeforePhotoId);
    entity.HasIndex(order => order.AfterPhotoId);
    // 三個 HasOne 只為導航；migration 會把 FK drop 掉（AGENTS.md 死規定）
    entity.HasOne(order => order.SiteCategoryDict).WithMany()
        .HasForeignKey(order => order.SiteCategoryDictId).OnDelete(DeleteBehavior.Restrict);
    entity.HasOne(order => order.BeforePhoto).WithMany()
        .HasForeignKey(order => order.BeforePhotoId).OnDelete(DeleteBehavior.Restrict);
    entity.HasOne(order => order.AfterPhoto).WithMany()
        .HasForeignKey(order => order.AfterPhotoId).OnDelete(DeleteBehavior.Restrict);
});
```

不要加 `HasQueryFilter`（硬刪除，和 `Receipt` 一致）。

- [ ] **Step 5: Seed 字典**

`backend/Common/SeedData.cs` 的 `systemGroups` 加 `("AccountingVariationOrder", "變更單據照片", 5)`；在 `AttendancePosition` seed 之後加：

```csharp
if (!await db.SysDicts.IgnoreQueryFilters()
        .AnyAsync(dict => dict.GroupName == "AccountingVariationOrder" && dict.Value == "photo"))
    db.SysDicts.Add(new SysDict
    {
        GroupName = "AccountingVariationOrder", Value = "photo",
        Label = "變更單據照片", Sort = 1, Enabled = true
    });
await db.SaveChangesAsync();
```

- [ ] **Step 6: 產生 migration**

Run: `dotnet ef migrations add AddVariationOrders --project backend --startup-project backend`

打開 `backend/Migrations/<timestamp>_AddVariationOrders.cs`，在 `Up` 的 `CreateTable` / `CreateIndex` 之後加：

```csharp
migrationBuilder.Sql("""
    DO $$
    DECLARE constraint_name text;
    BEGIN
        FOR constraint_name IN
            SELECT conname FROM pg_constraint
            WHERE conrelid = 'accounting_variation_orders'::regclass AND contype = 'f'
        LOOP
            EXECUTE format('ALTER TABLE accounting_variation_orders DROP CONSTRAINT %I', constraint_name);
        END LOOP;
    END $$;
    """);
```

確認 `Down` 有 `migrationBuilder.DropTable(name: "accounting_variation_orders");`。不要保留任何 FK。

- [ ] **Step 7: 建置與整合檢查**

Run:
`dotnet build backend/MC.Erp.slnx`
`dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release -- --integration`
Expected: build 成功；整合檢查 `PASS`，包含表存在、0 FK、`photo` 字典。

- [ ] **Step 8: 回報（不要 commit）**

列出變更檔案與檢查結果；不執行 git commit。

---

### Task 2: FileService 支援變更單據照片

**Files:**
- Modify: `backend/Features/Storage/Services/FileService.cs`
- Modify: `tests/Accounting.Checks/Program.cs`（純靜態檢查）

**Interfaces:**
- Consumes: `FileService.FileTypeGroups`、`SysDictService`、`ICurrentUser`。
- Produces: `FileTypeGroups` 含 `"AccountingVariationOrder"`；`FindAsync(Guid id, CancellationToken ct = default) → Task<FileItem?>`（含 `TypeDict`）；所有 storage 出入口對 `AccountingVariationOrder` 與 `Accounting` 一樣 Admin-only。

- [ ] **Step 1: 先加靜態檢查**

`tests/Accounting.Checks/Program.cs` 加 `using MC.Erp.Features.Storage.Services;`，在現有 Check 附近加：

```csharp
Check(FileService.FileTypeGroups.Contains("AccountingVariationOrder"),
    "variation photo type is a storage category");
```

- [ ] **Step 2: 跑 Checks，確認失敗**

Run: `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release`
Expected: FAIL，訊息 `variation photo type is a storage category`。

- [ ] **Step 3: 改 FileService**

1. `FileTypeGroups` 加 `"AccountingVariationOrder"`。
2. 新增：

```csharp
public async Task<FileItem?> FindAsync(Guid id, CancellationToken ct = default)
{
    ct = context.HttpContext?.RequestAborted ?? ct;
    return await db.FileItems.AsNoTracking().Include(file => file.TypeDict)
        .FirstOrDefaultAsync(file => file.Id == id && !file.IsDeleted, ct);
}
```

3. 以下方法原本只判斷 `GroupName == "Accounting"`，改成兩個分組都 Admin-only：
   - 記憶體判斷（`上传Async`、`下载Async`、`压缩Async`、`删除Async`、`類別選項Async`）用 private helper `IsAdminOnlyGroup(string? group) => group is "Accounting" or "AccountingVariationOrder"`。
   - **EF 查詢內不要呼叫 helper**（EF 無法翻譯）：`列表Async` 與 `按Md5下载Async` 直接寫 `f.TypeDict.GroupName != "Accounting" && f.TypeDict.GroupName != "AccountingVariationOrder"`。
   - 非 Admin 的 `列表Async` 是 **200 + 過濾掉**（和 `Accounting` 現況一致）；`上传Async` / `下载Async` 才拋 403。

- [ ] **Step 4: 跑 Checks 與建置**

Run:
`dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release`
`dotnet build backend/MC.Erp.slnx`
Expected: PASS；build 成功。

- [ ] **Step 5: 回報（不要 commit）**

---

### Task 3: Repository、Service、Endpoints、`.http` 與 API 整合檢查

**Files:**
- Create: `backend/Features/VariationOrder/Repositories/VariationOrderRepository.cs`
- Create: `backend/Features/VariationOrder/Services/VariationOrderService.cs`
- Create: `backend/Features/VariationOrder/Endpoints/VariationOrderEndpoints.cs`
- Create: `backend/Features/VariationOrder/VariationOrder.http`
- Modify: `backend/Program.cs`（using、DI、map）
- Modify: `tests/Accounting.Checks/IntegrationChecks.cs`（CRUD / 校驗 / 匯出 / 403）

**Interfaces:**
- Consumes: Task 1 的 `VariationOrder` / `ErpDbContext.VariationOrders`；Task 2 的 `FileService.FindAsync`；`SysDictService.SubtreeIdsAsync` / `ListByGroupAsync`；`Pagination.Normalize`；`ExceptionProblemFilter`。
- Produces: `/api/variation-orders` 的 6 個端點、`VariationOrderService`、`VariationOrderRepository`、`VariationOrder.http`。

- [ ] **Step 1: 先寫整合檢查（會失敗）**

在 `IntegrationChecks.cs` 加入 `using MC.Erp.Features.VariationOrder.Endpoints;`，並在 accounting 檢查之後加一個 `variation-orders` 段落。至少覆蓋：

```csharp
var photoTypeId = variationDictionary.EnumerateArray()
    .Single(dict => dict.GetProperty("value").GetString() == "photo").GetProperty("id").GetGuid();
async Task<Guid> UploadVariationPhoto(Guid type, byte[] bytes)
{
    using var form = new MultipartFormDataContent();
    var image = new ByteArrayContent(bytes);
    image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
    form.Add(image, "file", "vo.png");
    using var response = await client.PostAsync($"storage/files?type={type}", form);
    if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Upload photo: {response.StatusCode}");
    return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
}
var beforePhoto = await UploadVariationPhoto(photoTypeId, png);
var afterPhoto = await UploadVariationPhoto(photoTypeId, png);
var createdOrder = await Post("variation-orders", new
{
    siteCategoryDictId = categoryA,
    eventAt = "2026-01-01T10:00:00+08:00",
    beforePhotoId = beforePhoto,
    afterPhotoId = afterPhoto,
    remark = "test",
    laborDays = 3
});
var orderId = createdOrder.GetProperty("id").GetGuid();
var orderVersion = createdOrder.GetProperty("version").GetGuid();
Check((await Get($"variation-orders?siteCategoryId={categoryA}")).GetProperty("total").GetInt32() == 1,
    "variation order listed by site");
using (var stale = await client.PutAsJsonAsync($"variation-orders/{orderId}", new
{
    version = Guid.NewGuid(), siteCategoryDictId = categoryA,
    eventAt = "2026-01-01T10:00:00+08:00", beforePhotoId = beforePhoto,
    afterPhotoId = afterPhoto, remark = "stale", laborDays = 3
}))
    Check(stale.StatusCode == HttpStatusCode.Conflict, "stale variation order edit rejected");
using (var emptyExport = await client.GetAsync($"variation-orders/for-export?siteCategoryId={categoryA}&startAt=2025-01-01T00:00:00%2B08:00&endAt=2025-12-31T00:00:00%2B08:00"))
{
    Check(emptyExport.StatusCode == HttpStatusCode.OK, "empty variation export is 200");
    Check((await emptyExport.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").GetArrayLength() == 0,
        "empty variation export has no items");
}
```

再加：Remark 2001 字 → 400；缺地盤 → 400；照片給 `Accounting` 分類的 file → 400；4 MB + 1 byte 的圖 → 400；`startAt > endAt` → 200 空；`EventAt = null` 只在無日期範圍出現；替換照片後舊 `storage/files/{old}/download` → 404；刪記錄後記錄與照片都 404；Worker 打 `GET variation-orders` → 403；Worker `POST storage/files?type=<photoTypeId>` → 403；Worker `GET storage/files/{beforePhotoId}/download` → 403；Worker `GET storage/files?type=<photoTypeId>` → 200 且 items 不含 VO 照片。

- [ ] **Step 2: 跑整合檢查，確認失敗**

Run: `dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release -- --integration`
Expected: FAIL，`/api/variation-orders` 不存在（404）或型別不存在。

- [ ] **Step 3: Repository**

`VariationOrderRepository.cs` 照 `ReceiptRepository` 的模式，定義：

```csharp
public sealed record VariationOrderFilter(List<Guid>? SiteCategoryDictIds = null, DateTime? StartAt = null, DateTime? EndAt = null);
public sealed record VariationOrderRow(Guid Id, Guid Version, Guid SiteCategoryDictId, DateTime? EventAt,
    Guid? BeforePhotoId, Guid? AfterPhotoId, string? Remark, int? LaborDays, DateTime CreatedAt);
public sealed record VariationOrderDetailRow(Guid Id, Guid Version, Guid SiteCategoryDictId, DateTime? EventAt,
    DateTime? BeforeAt, DateTime? AfterAt, Guid? BeforePhotoId, Guid? AfterPhotoId,
    string? Remark, int? LaborDays, DateTime CreatedAt);

public sealed class VariationOrderRepository(ErpDbContext db, IHttpContextAccessor context)
{
    private CancellationToken Token => context.HttpContext?.RequestAborted ?? default;
    public async Task<(List<VariationOrderRow> Items, int Total)> ListAsync(VariationOrderFilter filter, int page, int pageSize);
    public async Task<List<VariationOrderRow>> ExportAsync(VariationOrderFilter filter);
    public async Task<VariationOrderDetailRow?> FindDetailAsync(Guid id);
    public async Task<VariationOrder?> FindTrackedAsync(Guid id);
    public async Task AddAsync(VariationOrder order);
    public async Task DeleteAsync(VariationOrder order);
    public async Task SaveAsync(VariationOrder order);
    public async Task<bool> PhotoInUseAsync(Guid fileId, Guid excludeId);
}
```

規則：
- `Filtered`：`AsNoTracking`；`SiteCategoryDictIds` 有值才 `Contains`；`StartAt` → `>=`；`EndAt` → `<`。
- `ListAsync`：`StartAt > EndAt` 回空；排序 `OrderBy(o => o.EventAt == null).ThenByDescending(o => o.EventAt).ThenByDescending(o => o.CreatedAt)`；`Count` + `Skip/Take`。
- `ExportAsync`：同樣篩選，排序 `OrderBy(o => o.EventAt == null).ThenBy(o => o.EventAt).ThenBy(o => o.CreatedAt)`；**不設 Take 上限**。
- `AddAsync` / `DeleteAsync`：`db.VariationOrders.Add/Remove`；save 失敗 detach（照 `ReceiptRepository`）。
- `SaveAsync`：`order.Version = Guid.NewGuid(); order.UpdatedAt = DateTime.UtcNow; await db.SaveChangesAsync();`
- `PhotoInUseAsync`：`AnyAsync(o => o.Id != excludeId && (o.BeforePhotoId == fileId || o.AfterPhotoId == fileId))`。

- [ ] **Step 4: Service**

`VariationOrderService.cs`：

```csharp
public sealed class VariationOrderService(VariationOrderRepository repo, FileService files,
    SysDictService dicts, ILogger<VariationOrderService> logger)
{
    public Task<(List<VariationOrderListItem> Items, int Total)> ListAsync(
        VariationOrderFilter filter, int page, int pageSize, CancellationToken ct = default);
    public Task<VariationOrderDetail> FindAsync(Guid id);
    public Task<VariationOrderDetail> CreateAsync(CreateVariationOrderRequest request);
    public Task<VariationOrderDetail> UpdateAsync(Guid id, UpdateVariationOrderRequest request);
    public Task DeleteAsync(Guid id);
    public Task<VariationOrderExport> ExportAsync(Guid siteCategoryId, DateTime? startAt, DateTime? endAt);
}
```

`VariationOrderListItem` / `VariationOrderDetail` / `VariationOrderExportItem` / `VariationOrderExport` 放在 Service 檔（記錄已含 `SiteName`、`SitePath`）。

規則：
- `EnsureSiteAsync(Guid id)`：`dicts.GetByIdAsync`；不存在或 `GroupName != "AccountingSiteCategory"` → `InvalidOperationException("請選擇有效地盤分類")`。**不檢查 enabled**（使用者已要求移除多餘校驗）。
- `EnsurePhotoAsync(Guid? fileId, string label, Guid excludeId)`：null 回 null；`files.FindAsync` null → `InvalidOperationException($"{label}不存在")`；`TypeDict?.GroupName != "AccountingVariationOrder"` → 400；`SizeBytes > UploadLimits.ImageBytes` → 400；`ContentType` 不是 `image/` → 400；`repo.PhotoInUseAsync(fileId, excludeId)` → 400。Before / After 可同時 null。
- `ToUtc(DateTimeOffset? value) => value?.UtcDateTime`。
- `Remark`：`string.IsNullOrWhiteSpace` → null，否則 `Trim()`；上限由 DTO `[property: MaxLength(2000)]` 負責，不在 Service 重複。
- `ListAsync`：`SiteCategoryDictIds` 只有一個時用 `dicts.SubtreeIdsAsync` 展開成自己＋子樹；呼叫 `repo.ListAsync`；用 `dicts.ListByGroupAsync("AccountingSiteCategory")` 建 `Dictionary<Guid, SysDict>`，把每行補 `SiteName` / `SitePath`。
- `SitePath`：從節點沿 `ParentId` 往上收集 `Label`，反轉後 `" / "` join；`HashSet<Guid>` 防環；找不到回空字串。
- `FindAsync`：`repo.FindDetailAsync` null → `KeyNotFoundException("變更單據不存在")`；補 `SiteName/SitePath`。
- `CreateAsync`：地盤 → 兩個照片 → new entity（`EventAt = ToUtc(...)`、`BeforeAt`、`AfterAt`、照片 ID、`Remark`、`LaborDays`）→ `repo.AddAsync` → `FindAsync`。
- `UpdateAsync`：`repo.FindTrackedAsync` null → 404；`order.Version != request.Version` → `throw new DbUpdateConcurrencyException()`；地盤／照片（`excludeId = id`）；記 `oldBefore/oldAfter`；賦值；`repo.SaveAsync`；保存成功後對舊照片（若不等於新 ID）`files.删除Async`，失敗只 `logger.LogWarning`。
- `DeleteAsync`：tracked null → 404；記兩個照片 ID；`repo.DeleteAsync`；逐個 `files.删除Async`，失敗只 log。
- `ExportAsync`：`EnsureSiteAsync`；`repo.ExportAsync`（已展開子樹）；0 條回 `Items = []`；頂層 `SiteName/SitePath` 用所選地盤；每項也補 `SiteName/SitePath`。

- [ ] **Step 5: Endpoints 與 DI**

`VariationOrderEndpoints.cs`：

```csharp
public static class VariationOrderEndpoints
{
    public static void MapVariationOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/variation-orders").WithTags("VariationOrder")
            .RequireAuthorization("admin").AddEndpointFilter<ExceptionProblemFilter>();

        group.MapGet("", async (Guid? siteCategoryId, DateTimeOffset? startAt, DateTimeOffset? endAt,
            int? page, int? pageSize, VariationOrderService service) => { /* PagedResult */ });
        group.MapGet("/for-export", async (Guid siteCategoryId, DateTimeOffset? startAt,
            DateTimeOffset? endAt, VariationOrderService service) => { /* Ok(export) */ });
        group.MapGet("/{id:guid}", async (Guid id, VariationOrderService service) => { /* Ok(detail) */ });
        group.MapPost("", async (CreateVariationOrderRequest request, VariationOrderService service) =>
        {
            var created = await service.CreateAsync(request);
            return TypedResults.Created($"/api/variation-orders/{created.Id}", created);
        });
        group.MapPut("/{id:guid}", async (Guid id, UpdateVariationOrderRequest request,
            VariationOrderService service) => TypedResults.Ok(await service.UpdateAsync(id, request)));
        group.MapDelete("/{id:guid}", async (Guid id, VariationOrderService service) =>
        {
            await service.DeleteAsync(id);
            return TypedResults.NoContent();
        });
    }
}
```

**注意**：`CreateVariationOrderRequest` / `UpdateVariationOrderRequest` 放在 Services 檔（見下），Endpoints 檔要 `using MC.Erp.Features.VariationOrder.Services;`。

請求 DTO 放在 `VariationOrderService.cs`（Services namespace；Endpoints 用 `using MC.Erp.Features.VariationOrder.Services;`），避免 Service 反向依賴 Endpoints：

```csharp
public sealed record CreateVariationOrderRequest(Guid SiteCategoryDictId, DateTimeOffset? EventAt,
    DateTimeOffset? BeforeAt, DateTimeOffset? AfterAt, Guid? BeforePhotoId, Guid? AfterPhotoId,
    [property: MaxLength(2000)] string? Remark, int? LaborDays);
public sealed record UpdateVariationOrderRequest(Guid Version, Guid SiteCategoryDictId, DateTimeOffset? EventAt,
    DateTimeOffset? BeforeAt, DateTimeOffset? AfterAt, Guid? BeforePhotoId, Guid? AfterPhotoId,
    [property: MaxLength(2000)] string? Remark, int? LaborDays);
```

回應 record：`VariationOrderListResponse` / `VariationOrderDetailResponse` / `VariationOrderExportItemResponse` / `VariationOrderExportResponse`，欄位照設計文檔 §5.1 / §5.4。

`Program.cs`：
- `using MC.Erp.Features.VariationOrder.Endpoints;`、`.Repositories;`、`.Services;`
- `builder.Services.AddScoped<VariationOrderRepository>();`、`AddScoped<VariationOrderService>();`
- `app.MapVariationOrderEndpoints();`（放在 `MapAccountingEndpoints()` 附近）

- [ ] **Step 6: `.http` 範例**

`backend/Features/VariationOrder/VariationOrder.http` 加：list / detail / create / update / delete / for-export，使用 `Authorization: Bearer {{token}}` 佔位；不要放真實 token。

- [ ] **Step 7: 建置與整合檢查**

Run:
`dotnet build backend/MC.Erp.slnx`
`dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release -- --integration`
Expected: PASS；所有 CRUD／篩選／匯出／403 檢查通過。

- [ ] **Step 8: 回報（不要 commit）**

---

### Task 4: 前端 API、列印分頁純函數、Check 腳本

**Files:**
- Create: `frontend/src/api/variationOrder.ts`
- Create: `frontend/src/utils/variationOrderPrint.ts`
- Create: `frontend/scripts/check-variation-order.ts`
- Modify: `frontend/package.json`（`check` 加第三個腳本）

**Interfaces:**
- Consumes: `request`、`PagedResult`、`SysDictDto`。
- Produces: `listVariationOrders` / `getVariationOrder` / `createVariationOrder` / `updateVariationOrder` / `deleteVariationOrder` / `variationOrdersForExport`；`paginateVariationOrder(items, rowsPerPage = 2)`。

- [ ] **Step 1: 先寫失敗的純函數檢查**

`frontend/scripts/check-variation-order.ts`：

```ts
import { paginateVariationOrder } from '../src/utils/variationOrderPrint.ts'

let checks = 0
function check(condition: boolean, message: string) {
  if (!condition) throw new Error(message)
  checks++
}
const rows = (n: number) => Array.from({ length: n }, (_, index) => ({ id: String(index) }))

check(paginateVariationOrder(rows(0)).length === 0, '0 rows -> 0 pages')
check(paginateVariationOrder(rows(1)).length === 1, '1 row -> 1 page')
check(paginateVariationOrder(rows(2)).length === 2, '2 rows -> 2 pages (signature page)')
check(paginateVariationOrder(rows(3)).length === 2, '3 rows -> 2 pages')
check(paginateVariationOrder(rows(4)).length === 3, '4 rows -> 3 pages')
check(paginateVariationOrder(rows(5)).length === 3, '5 rows -> 3 pages')
const two = paginateVariationOrder(rows(2))
check(two[0].rows.length === 2 && two[0].showSummary === false, 'full first page has no summary')
check(two[1].rows.length === 0 && two[1].showSummary === true, 'full last page gets signature page')
const three = paginateVariationOrder(rows(3))
check(three[1].rows.length === 1 && three[1].showSummary === true, 'one-row last page carries summary')
console.log(`PASS: ${checks} variation order print pagination checks`)
```

`package.json` 的 `check` 改為：
`node --experimental-strip-types scripts/check-crop.ts && node --experimental-strip-types scripts/check-dicts.ts && node --experimental-strip-types scripts/check-variation-order.ts`

- [ ] **Step 2: 跑 check，確認失敗**

Run: `pnpm -C frontend run check`
Expected: FAIL，`Cannot find module '../src/utils/variationOrderPrint.ts'` 或 `paginateVariationOrder is not a function`。

- [ ] **Step 3: 實作 `paginateVariationOrder`**

`frontend/src/utils/variationOrderPrint.ts`：

```ts
export interface VariationOrderPrintPage<T> {
  rows: T[]
  showSummary: boolean
}

/** 每頁 rowsPerPage 行；最後一頁剛好滿行時，追加一頁 0 行的簽名頁。0 行回空陣列。 */
export function paginateVariationOrder<T>(items: T[], rowsPerPage = 2): VariationOrderPrintPage<T>[] {
  if (items.length === 0) return []
  const pages: VariationOrderPrintPage<T>[] = []
  for (let index = 0; index < items.length; index += rowsPerPage) {
    pages.push({ rows: items.slice(index, index + rowsPerPage), showSummary: false })
  }
  const last = pages[pages.length - 1]
  if (last.rows.length === rowsPerPage) pages.push({ rows: [], showSummary: true })
  else last.showSummary = true
  return pages
}
```

- [ ] **Step 4: 跑 check，確認通過**

Run: `pnpm -C frontend run check`
Expected: `PASS: 9 variation order print pagination checks` 並退出 0。

- [ ] **Step 5: 前端 API**

`frontend/src/api/variationOrder.ts`：

```ts
import request from './request'
import type { PagedResult } from './system'

export interface VariationOrderDto {
  id: string
  version: string
  siteCategoryDictId: string
  siteName: string
  sitePath: string
  eventAt: string | null
  beforeAt: string | null
  afterAt: string | null
  beforePhotoId: string | null
  afterPhotoId: string | null
  remark: string | null
  laborDays: number | null
  createdAt: string
}

export interface VariationOrderQuery {
  siteCategoryId?: string
  startAt?: string
  endAt?: string
}

export interface SaveVariationOrder {
  siteCategoryDictId: string
  eventAt: string | null
  beforeAt?: string | null
  afterAt?: string | null
  beforePhotoId: string | null
  afterPhotoId: string | null
  remark: string | null
  laborDays: number | null
}

export interface UpdateVariationOrder extends SaveVariationOrder { version: string }

export interface VariationOrderExportItem {
  id: string
  eventAt: string | null
  beforePhotoId: string | null
  afterPhotoId: string | null
  remark: string | null
  laborDays: number | null
  siteName: string
  sitePath: string
}

export interface VariationOrderExport {
  siteCategoryDictId: string
  siteName: string
  sitePath: string
  items: VariationOrderExportItem[]
}

export async function listVariationOrders(query: VariationOrderQuery, page = 1, pageSize = 20): Promise<PagedResult<VariationOrderDto>> {
  return (await request.get('/variation-orders', { params: { ...query, page, pageSize } })) as PagedResult<VariationOrderDto>
}
export async function getVariationOrder(id: string): Promise<VariationOrderDto> {
  return (await request.get(`/variation-orders/${id}`)) as VariationOrderDto
}
export async function createVariationOrder(payload: SaveVariationOrder): Promise<VariationOrderDto> {
  return (await request.post('/variation-orders', payload)) as VariationOrderDto
}
export async function updateVariationOrder(id: string, payload: UpdateVariationOrder): Promise<VariationOrderDto> {
  return (await request.put(`/variation-orders/${id}`, payload)) as VariationOrderDto
}
export async function deleteVariationOrder(id: string): Promise<void> {
  await request.delete(`/variation-orders/${id}`)
}
export async function variationOrdersForExport(query: { siteCategoryId: string; startAt?: string; endAt?: string }): Promise<VariationOrderExport> {
  return (await request.get('/variation-orders/for-export', { params: query })) as VariationOrderExport
}
```

- [ ] **Step 6: 型別建置**

Run: `pnpm -C frontend run build`
Expected: build 成功。

- [ ] **Step 7: 回報（不要 commit）**

---

### Task 5: 菜單、路由、列表頁、縮圖元件

**Files:**
- Modify: `frontend/src/layouts/MainLayout.vue`
- Modify: `frontend/src/router/index.ts`
- Create: `frontend/src/views/variationOrder/VariationOrderView.vue`
- Create: `frontend/src/components/variationOrder/PhotoThumb.vue`

**Interfaces:**
- Consumes: Task 4 的 `listVariationOrders`、`getVariationOrder`、`deleteVariationOrder`；`DictTreeSelect`；`getFileBlob`；`dictPath`。
- Produces: `/variation-orders` 列表頁；`PhotoThumb`（props `fileId: string | null`、`alt?: string`、`large?: boolean`）。

- [ ] **Step 1: 菜單**

`MainLayout.vue` 的 `menus` 在 accounting 與 storage 之間加：

```ts
{ path: '/variation-orders', name: 'variation-orders', title: '變更單據', icon: 'image' },
```

`visibleMenus` 改為：

```ts
const visibleMenus = computed(() => menus.filter(menu =>
  (menu.name !== 'accounting' && menu.name !== 'variation-orders') || isAdmin.value))
```

- [ ] **Step 2: 路由**

`router/index.ts` 的 `/` children 加：

```ts
{
  path: 'variation-orders',
  name: 'variation-orders',
  component: () => import('@/views/variationOrder/VariationOrderView.vue'),
  meta: { title: '變更單據' },
},
```

Task 7 再加 top-level `/print/variation-order`；本任務先不加。

- [ ] **Step 3: `PhotoThumb`**

`frontend/src/components/variationOrder/PhotoThumb.vue`：

```vue
<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { getFileBlob } from '@/api/storage'

const props = withDefaults(defineProps<{
  fileId: string | null
  alt?: string
  large?: boolean
}>(), { alt: '照片', large: false })

const url = ref('')
const failed = ref(false)
function revoke() {
  if (url.value) URL.revokeObjectURL(url.value)
  url.value = ''
}
watch(() => props.fileId, async (id) => {
  revoke()
  failed.value = false
  if (!id) return
  try { url.value = URL.createObjectURL(await getFileBlob(id)) }
  catch { failed.value = true }
}, { immediate: true })
onBeforeUnmount(revoke)
</script>

<template>
  <div class="photo-thumb" :class="{ large }">
    <img v-if="url" :src="url" :alt="alt" />
    <span v-else-if="failed">圖片載入失敗</span>
    <span v-else>無圖片</span>
  </div>
</template>

<style scoped>
.photo-thumb { width: 64px; height: 48px; display: flex; align-items: center; justify-content: center;
  overflow: hidden; border-radius: 4px; background: #f2f4f7; color: #98a2b3; font-size: 12px; }
.photo-thumb.large { width: 280px; height: 210px; }
.photo-thumb img { width: 100%; height: 100%; object-fit: cover; }
</style>
```

- [ ] **Step 4: 列表頁（先不含新增／編輯）**

`VariationOrderView.vue`：
- `onMounted`：`siteCategories = await listSysDictsByGroup('AccountingSiteCategory')`；`load()`。
- 篩選：`DictTreeSelect v-model="filter.siteCategoryId" :dicts="siteCategories" clearable placeholder="全部地盤"`；`el-date-picker v-model="dates" type="daterange" value-format="YYYY-MM-DD"`；查詢／重置。
- `query()`：`siteCategoryId: filter.siteCategoryId || undefined`；`startAt: dates?.[0] ? dayStartIso(dates[0]) : undefined`；`endAt: dates?.[1] ? dayStartIso(addDays(dates[1], 1)) : undefined`。`dayStartIso(date) = new Date(\`${date}T00:00:00+08:00\`).toISOString()`；`addDays` 用本地日期加一天。
- 表格：序號、地盤（`sitePath`）、事件時間（`formatDateTime(eventAt)`，空顯示 `—`）、Before/After（`PhotoThumb`）、備註、工數、操作（詳情／刪除）。
- 分頁 20；`loading`；空狀態；刪除 `ElMessageBox.confirm` 後 `deleteVariationOrder`，成功 reload。
- 詳情：`getVariationOrder(id)`，大圖 `PhotoThumb large`、地盤、事件時間、備註、工數、建立時間。
- `formatDateTime(value: string | null)`：`value ? new Intl.DateTimeFormat('zh-HK', { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(value)) : '—'`。
- 本任務不顯示「新增／編輯」按鈕；Task 6 接表單後再加，避免引用不存在的元件。

- [ ] **Step 5: 建置與手動檢查**

Run: `pnpm -C frontend run build`
Expected: build 成功。
手動：Admin 登入後側欄「會計收據」下面看到「變更單據」；非 Admin 看不到；列表空狀態、分頁、地盤篩選、日期篩選、詳情、刪除正常。

- [ ] **Step 6: 回報（不要 commit）**

---

### Task 6: 表單對話框、Before/After 上傳、新增／編輯

**Files:**
- Create: `frontend/src/components/variationOrder/VariationPhotoUpload.vue`
- Create: `frontend/src/views/variationOrder/VariationOrderFormDialog.vue`
- Modify: `frontend/src/views/variationOrder/VariationOrderView.vue`（新增／編輯按鈕與對話框）

**Interfaces:**
- Consumes: Task 4 的 `createVariationOrder` / `updateVariationOrder`；`uploadFile` / `deleteFile`；`compressImage` / `MAX_UPLOAD_BYTES`；`DictTreeSelect`；`PhotoThumb`。
- Produces: `VariationPhotoUpload`（`modelValue: string | null`、`photoTypeId: string`、`label: string`、`v-model:uploading`；emit `uploaded(id)`）；`VariationOrderFormDialog`（`v-model`、`order: VariationOrderDto | null`、`siteCategories: SysDictDto[]`、`photoTypeId: string`；emit `saved`）。

- [ ] **Step 1: 上傳元件**

`VariationPhotoUpload.vue`：
- `const model = defineModel<string | null>({ default: null })`；`const uploading = defineModel<boolean>('uploading', { default: false })`；`const emit = defineEmits<{ uploaded: [id: string] }>()`。
- Props：`photoTypeId: string`、`label: string`。
- `<input type="file" accept="image/jpeg,image/png" @change="choose">`；點擊上傳／拖放皆可。
- `choose`：file 必須 `image/jpeg`/`image/png` 且 size > 0；`compressImage(file, { targetBytes: MAX_UPLOAD_BYTES, minQuality: 0.7, maxEdge: 2560 })`；用 `jpegFileName` 建新 `File`（type `image/jpeg`）；`uploadFile(photoTypeId, compressed)`；`model.value = uploaded.id`；`emit('uploaded', uploaded.id)`；失敗 `ElMessage.error`；finally `uploading.value = false`。
- 預覽用 `PhotoThumb :file-id="model"`；「移除」按鈕只把 `model.value = null`，不刪 storage（取消時由表單清理）。
- `photoTypeId` 空時禁用上傳並顯示「請先在系統字典配置變更單據照片類別」。

- [ ] **Step 2: 表單對話框**

`VariationOrderFormDialog.vue`：
- Props：`order: VariationOrderDto | null`、`siteCategories: SysDictDto[]`、`photoTypeId: string`；`const visible = defineModel<boolean>()`；`const emit = defineEmits<{ saved: [] }>()`；`const newPhotoIds = new Set<string>()`；`let savedOnce = false`。
- 表單：`siteCategoryDictId`（`DictTreeSelect`，必填，不可 clear）、`eventAt`（`el-date-picker type="datetime" value-format="YYYY-MM-DDTHH:mm:ss"`，可空，預設開啟時現在）、`beforePhotoId` / `afterPhotoId`（`VariationPhotoUpload`）、`remark`（textarea maxlength 2000 show-word-limit）、`laborDays`（`el-input-number :min="0" :precision="0"`，可空）。
- 兩個 `VariationPhotoUpload` 都 `@uploaded="newPhotoIds.add($event)"`；`<el-dialog ... @closed="cleanupNewPhotos">`。
- 本地時間 helper：

```ts
function toLocalInput(value: string | null): string | null {
  if (!value) return null
  const date = new Date(value)
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`
}
function toIso(value: string | null): string | null {
  return value ? new Date(value).toISOString() : null
}
```

- 開啟時：`savedOnce = false`；`newPhotoIds.clear()`；`order ? fill(order) : reset()`；`reset` 的 `eventAt` 設 `toLocalInput(new Date().toISOString())`；`laborDays = null`；`remark = ''`；照片 null。
- 保存：`formRef.validate()`；payload：

```ts
const payload = {
  siteCategoryDictId: form.siteCategoryDictId,
  eventAt: toIso(form.eventAt),
  beforeAt: order?.beforeAt ?? null,
  afterAt: order?.afterAt ?? null,
  beforePhotoId: form.beforePhotoId,
  afterPhotoId: form.afterPhotoId,
  remark: form.remark.trim() || null,
  laborDays: form.laborDays,
}
```

create 用 `createVariationOrder(payload)`；edit 用 `updateVariationOrder(order.id, { ...payload, version: order.version })`。成功 `savedOnce = true`、`ElMessage.success`、emit `saved`、`visible = false`。
- 保存成功後，對 `newPhotoIds` 內不在最終 payload 的 id 也 `deleteFile`（catch），再 `newPhotoIds.clear()`；避免「上傳後又移除」留下孤兒。
- 取消／右上角關閉：`@closed="cleanupNewPhotos"`；若 `savedOnce` 為 true 直接清空 set 返回；否則對 `newPhotoIds` 內、且不等於 `order?.beforePhotoId` / `order?.afterPhotoId` 的 id 呼叫 `deleteFile(id).catch(() => {})`，最後 `newPhotoIds.clear()`；不刪原有圖片。
- 校驗只有 `siteCategoryDictId` 必填；不設「至少一張圖」或「備註必填」。
- `uploading` 任一 true 時禁用保存。

- [ ] **Step 3: 接回列表頁**

`VariationOrderView.vue`：
- 取得 `photoTypeId`：`listSysDictsByGroup('AccountingVariationOrder')` 找 `value === 'photo'`；找不到時 `photoTypeId = ''`，列表仍可看，表單顯示提示。
- 加「新增」按鈕：`formOrder = null; formVisible = true`。
- 每行「編輯」：先 `getVariationOrder(row.id)` 取完整 detail（含 `beforeAt/afterAt`），再 `formOrder = detail; formVisible = true`。
- `VariationOrderFormDialog v-model="formVisible" :order="formOrder" :site-categories="siteCategories" :photo-type-id="photoTypeId" @saved="load"`。
- 保留 Task 5 的詳情／刪除。

- [ ] **Step 4: 建置與手動檢查**

Run: `pnpm -C frontend run build`
手動：
1. 新增只有地盤、沒有圖片／備註／時間／工數的記錄 → 成功。
2. 新增有 Before 或 After 單邊、兩邊都有的記錄 → 成功。
3. 事件時間留空 → 列表顯示 `—`。
4. 編輯替換照片 → 舊圖在 storage 下載 404，新圖正常。
5. 取消本次新上傳 → 未保存的 fileId 被清理。
6. 上傳 >4MB 原圖 → 前端壓到 4MB 內或提示。

- [ ] **Step 5: 回報（不要 commit）**

---

### Task 7: 匯出對話框、A4 列印頁、Logo

**Files:**
- Create: `frontend/src/views/variationOrder/VariationOrderExportDialog.vue`
- Create: `frontend/src/views/variationOrder/VariationOrderPrintView.vue`
- Create: `frontend/public/msucce-logo.png`
- Modify: `frontend/src/views/variationOrder/VariationOrderView.vue`（導出按鈕／對話框）
- Modify: `frontend/src/router/index.ts`（top-level 列印路由）

**Interfaces:**
- Consumes: Task 4 的 `listVariationOrders` / `variationOrdersForExport`；`getFileBlob`；`paginateVariationOrder`；`dictPath`。
- Produces: `/print/variation-order` 頁；`VariationOrderExportDialog`。

- [ ] **Step 1: 列印路由**

`router/index.ts` 在 `/` 路由之前或之後加 top-level：

```ts
{
  path: '/print/variation-order',
  name: 'variation-order-print',
  component: () => import('@/views/variationOrder/VariationOrderPrintView.vue'),
  meta: { requiresAuth: true, title: '變更單據 PDF' },
},
```

- [ ] **Step 2: 匯出對話框**

`VariationOrderExportDialog.vue`：
- `const visible = defineModel<boolean>()`；props：`siteCategories: SysDictDto[]`、`initialSiteCategoryId: string`、`initialStartAt: string`、`initialEndAt: string`。
- 表單：`siteCategoryId`（必填，`DictTreeSelect`）、`dates`（可空）、`to`、`attn`、`ref`、`date`、`project`。
- 打開時：帶入列表的 site / dates；`ref = \`HKU-VO-${yyyyMMdd}\``；`date = 今天 YYYY-MM-DD`；`project = dictPath(所選地盤, siteCategories)`；`to/attn` 空。
- `project` 被手動改過後，地盤變更不再覆蓋；用 `projectTouched` 標記 `@input`。
- 生成流程：
  1. 同步 `const win = window.open('', '_blank')`；被擋 → `ElMessage.warning`，return。
  2. `const query = { siteCategoryId, startAt: dates?.[0] ? dayStartIso(dates[0]) : undefined, endAt: dates?.[1] ? dayStartIso(addDays(dates[1], 1)) : undefined }`。
  3. `const result = await listVariationOrders(query, 1, 1)`；`total === 0` → `win.close()`、提示沒有資料、return（不設上限）。
  4. 組 print query：`siteCategoryId`、`to`、`attn`、`ref`、`date`、`project`、`startAt`、`endAt`（空字串省略）。
  5. `win.location.href = router.resolve({ name: 'variation-order-print', query: printQuery }).href`；`visible = false`。
  6. catch → `win.close()`。
- 日期 helper 與 Task 5 相同（`dayStartIso` / `addDays`），可抽到 `frontend/src/utils/variationOrderPrint.ts` 共用，避免兩份。

- [ ] **Step 3: 列印頁資料**

`VariationOrderPrintView.vue`：
- `const q = (name: string) => { const value = route.query[name]; return typeof value === 'string' ? value : '' }`。
- `siteCategoryId = q('siteCategoryId')` 必填；缺 → 顯示錯誤，不呼叫 API。
- `variationOrdersForExport({ siteCategoryId, startAt: q('startAt') || undefined, endAt: q('endAt') || undefined })`。
- `items`；`pages = paginateVariationOrder(items)`；`totalLabor = items.reduce((sum, item) => sum + (item.laborDays ?? 0), 0)`。
- 逐張 `getFileBlob` 建 `URL.createObjectURL`；`beforeUrls` / `afterUrls` 以 item.id 為 key；失敗留空；`onBeforeUnmount` 全部 revoke。
- `formatDateTime` 同列表頁。

- [ ] **Step 4: 列印頁模板與 CSS**

每個 `.a4-page`：
- 信頭：`/msucce-logo.png` + 「銘成工程有限公司」+ 「MSUCCE ENGINEERING CO. LIMITED」。
- 第 1 頁：`To / Attn / Ref. No. / Date` 雙線表（Attn 空也保留行）；`Project:` 細線。
- 表格（`pageIndex === 0` 才顯示表頭）：`# | Before | After | Remark`；`#` 用全域序號 `pageIndex * 2 + rowIndex + 1`。
- 每行：Before/After 用 `<img :src="beforeUrls[item.id]">`（沒有就留白）；Remark 區依序顯示 `EventAt` 小字（有才顯示）、`item.remark`（有才顯示）、`所需 N 工`（`laborDays` 有值才顯示）。
- `page.rows.length === 0` 的簽名頁：不畫表格，直接合計＋簽名。
- 合計框：「以上更改均已起貨」；`totalLabor > 0` 加「，所需工數總和為 {{ totalLabor }} 工」。
- 簽名區：`For and on behalf of` / `Msucce Engineering CO., Ltd` / 空白線 / `(Company Chop & Signature)`。
- 頁腳：只有頁碼 `pageIndex + 1`。
- CSS：

```css
@page { size: A4; margin: 0; }
.a4-page { width: 210mm; min-height: 297mm; padding: 12mm 14mm 14mm; box-sizing: border-box;
  page-break-after: always; background: #fff; }
.a4-page:last-child { page-break-after: auto; }
table { width: 100%; border-collapse: collapse; table-layout: fixed; }
.before, .after { width: 56mm; }
.remark { width: 56mm; }
.index { width: 10mm; }
td { border: 1px solid #000; vertical-align: top; }
td img { max-width: 100%; max-height: 62mm; object-fit: contain; display: block; margin: auto; }
@media print { .no-print { display: none; } body { background: #fff; } .a4-page { box-shadow: none; margin: 0; } }
@media screen { body { background: #eef1f5; } .a4-page { margin: 12px auto; box-shadow: 0 2px 8px rgba(0,0,0,.12); } }
```

- 工具列（`.no-print`）：列印／另存 PDF（`window.print()`）、返回 `/variation-orders`、提示「在列印對話框選 A4，關閉頁眉頁腳」；不自動列印。

- [ ] **Step 5: Logo**

- 從 `D:\Menu\铭成\HKU-VO-01(1).pdf` 第 1 頁裁出左上 MC logo（render 144 DPI 時約 x=150–430、y=85–250，取實際內容為準），存成 `frontend/public/msucce-logo.png`。
- 若無法取得清晰 logo，header 只放公司名文字，並在回報中說明缺 logo；**不要用假 logo**。

- [ ] **Step 6: 列表頁接匯出**

`VariationOrderView.vue` 加「導出 PDF」按鈕，打開 `VariationOrderExportDialog`，傳入目前 `filter.siteCategoryId`、`dates` 的 `YYYY-MM-DD`；對話框的「地盤必填」由表單規則處理。

- [ ] **Step 7: 建置與手動列印**

Run: `pnpm -C frontend run build`
手動（Chrome / Edge）：
1. 列表有 1 條 → 1 頁，合計／簽名同頁；2 條 → 2 頁（第 2 頁簽名）；3 條 → 2 頁（第 2 頁 1 行＋簽名）。
2. 每頁都有信頭；第 1 頁有 To/Attn/Ref/Date/Project；續頁不重複表頭。
3. 圖片不爆版；空 Before/After 留白；EventAt 小字、Remark、「所需 N 工」正確。
4. 0 條 → 提示沒有資料，不開列印頁。
5. 「列印／另存為 PDF」可存出可開的 PDF；A4；關閉頁眉頁腳後頁碼只有數字。

- [ ] **Step 8: 回報（不要 commit）**

---

### Task 8: 文檔同步與最終驗證

**Files:**
- Create: `specs/domain/variation-order.md`
- Modify: `specs/status.md`（入口／端點／權限）
- Modify: `specs/architecture.md`（目錄樹、表、字典）
- Modify: `specs/design-system.md`（A4 列印頁模式）
- Modify: `specs/README.md`（索引）
- Modify: `docs/superpowers/specs/2026-12-11-variation-order-design.md`（狀態改為已批准；檔案清單補 `VariationOrderFormDialog.vue`）
- Modify: `docs/superpowers/plans/2026-12-11-variation-order.md`（如實作中檔名有調整，回寫）

**Interfaces:**
- Consumes: 全部前序任務。
- Produces: 與程式一致的 specs。

- [ ] **Step 1: domain 文檔**

`specs/domain/variation-order.md` 寫：資料欄位與可空、地盤必填、照片可空、`EventAt` UTC/本地、列表/匯出日期語義、匯出不限筆數、PDF 版式（2 行／頁、簽名頁、續頁表頭）、權限、無 FK。內容照設計文檔 §3–§8，不要貼整份 plan。

- [ ] **Step 2: 其他 specs**

- `specs/status.md`：加「變更單據」入口，`/variation-orders`、`/api/variation-orders`、Admin、列印頁 `/print/variation-order`。
- `specs/architecture.md`：目錄樹加 `Features/VariationOrder`；數據庫加 `accounting_variation_orders` 與索引；字典加 `AccountingVariationOrder`。
- `specs/design-system.md`：加 A4 列印頁模式（`@page`、`.a4-page`、2 行／頁、列印隱藏工具列）。
- `specs/README.md`：domain 索引加 `variation-order.md`。

- [ ] **Step 3: 設計文檔回寫**

`docs/superpowers/specs/2026-12-11-variation-order-design.md`：
- 狀態 `待使用者審閱` → `已批准（2026-12-11）`。
- 前端檔案清單補 `VariationOrderFormDialog.vue`；如實作把 `variantOrder` 目錄大小寫調整，文檔同步。

- [ ] **Step 4: 依序跑完整驗證**

```powershell
dotnet build backend/MC.Erp.slnx
dotnet run --project tests/Identity.Checks/Identity.Checks.csproj -c Release
dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release
dotnet run --project tests/Attendance.Checks/Attendance.Checks.csproj -c Release
dotnet run --project tests/Accounting.Checks/Accounting.Checks.csproj -c Release -- --integration
pnpm -C frontend run build
pnpm -C frontend run check
pwsh -File scripts/check.ps1
pwsh -File scripts/check-docs.ps1
```

Expected：全部 PASS。`--integration` 需要本機 PostgreSQL；沒有資料庫時如實回報「未跑整合」，不要偽稱通過。

- [ ] **Step 5: 最終手動清單**

- 菜單與「會計收據」同級；非 Admin 看不到；直接打 `/api/variation-orders` 403。
- 只有地盤必填；無圖／無備註／無時間／無工數都能存。
- 列表地盤含下級；日期只給一側；`EventAt=null` 在無日期範圍出現、有範圍不出現。
- 編輯版本衝突 409（可用兩個分頁模擬）；刪除後記錄與照片都消失。
- 匯出對話框帶入列表地盤／日期；0 條提示；A4 版式與範本一致；另存 PDF 可開。
- `git status` 只顯示預期變更；**沒有新 commit**。

- [ ] **Step 6: 回報**

列出變更檔案、驗證結果、手動列印結果、未做事項（例如資料庫不可用時的整合檢查）。不要 commit。

---

## 實作順序

Task 1 → 2 → 3 → 4 → 5 → 6 → 7 → 8。Task 1–3 是後端；Task 4–7 是前端；Task 8 是文檔與總驗證。每個 Task 結束先回報，不要跳過檢查直接進下一個。
