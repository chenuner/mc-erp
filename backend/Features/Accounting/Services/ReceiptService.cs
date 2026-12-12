using System.Text.Json;
using System.Text.RegularExpressions;
using MC.Erp.Common.Files;
using MC.Erp.Common.Infrastructure.Ocr;
using MC.Erp.Features.Accounting.Entities;
using MC.Erp.Features.Accounting.Repositories;
using MC.Erp.Features.Storage.Services;
using MC.Erp.Features.System.Entities;
using MC.Erp.Features.System.Services;
using Microsoft.EntityFrameworkCore;

namespace MC.Erp.Features.Accounting.Services;

public sealed record UpdateReceiptRequest(Guid Version, Guid DocumentTypeDictId,
    Guid Type, Guid? SiteCategoryDictId, DateOnly? ReceiptDate, decimal? Amount,
    string? CurrencyCode, string? MerchantName, string? InvoiceNumber, string? Remark);

/// <summary>OCR 建議值；只供前端參考填入，不會直接改寫票據資料。每個欄位帶 Azure 回報的置信度。</summary>
public sealed record OcrSuggestion(OcrField<string?> MerchantName, OcrField<DateOnly?> ReceiptDate,
    OcrField<decimal?> Amount, OcrField<string?> CurrencyCode, OcrField<string?> InvoiceNumber,
    string? CategoryValue, IReadOnlyList<string> ReviewFields)
{
    /// <summary>有欄位低於置信度閾值，前端須提示人工複核。</summary>
    public bool NeedsReview => ReviewFields.Count > 0;
}

public sealed class ReceiptService(ReceiptRepository repo, FileService files, SysDictService dicts,
    IOcrService ocr, ExchangeRateService rates, ILogger<ReceiptService> logger)
{
    public bool OcrConfigured => ocr.IsConfigured;

    /// <summary>列表篩選一律含下級：選「牛房」要連「牛房 · 一樓」的票據一起算，與樹形下拉口徑一致。</summary>
    public async Task<(List<ReceiptListItem> Items, int Total, ReceiptTotals Totals)> ListAsync(
        ReceiptFilter filter, int page, int pageSize, CancellationToken ct = default)
        => await repo.ListAsync(await ExpandFilterAsync(filter, ct), page, pageSize);

    /// <summary>
    /// 工作台支出統計。月份缺省用香港當月；日曆補齊整月、趨勢補齊 12 個月，
    /// 讓前端不用自己補零，也不會因為某個月沒有票據就把格數算錯。
    /// </summary>
    public async Task<SpendingStatsDto> GetSpendingStatsAsync(string? month, CancellationToken ct = default)
    {
        var today = ExchangeRateRules.HkToday(DateTime.UtcNow);
        if (!SpendingMonth.TryParse(month, today, out var start, out var end, out var error))
            throw new InvalidOperationException(error!);
        var trendStart = SpendingMonth.TrendStart(start);
        var aggregates = await repo.SpendingStatsAsync(start, end, trendStart, start.AddMonths(-1), start.AddDays(-1));

        var dailyByDate = aggregates.Daily.ToDictionary(item => item.Date);
        var daily = Enumerable.Range(0, end.DayNumber - start.DayNumber + 1)
            .Select(offset => start.AddDays(offset))
            .Select(day => dailyByDate.GetValueOrDefault(day, new DailySpend(day, 0m, 0)))
            .ToList();

        var trendByMonth = aggregates.Trend.ToDictionary(item => item.Month);
        var monthlyTrend = Enumerable.Range(0, 12)
            .Select(offset => trendStart.AddMonths(offset))
            .Select(first => $"{first.Year:D4}-{first.Month:D2}")
            .Select(label => trendByMonth.GetValueOrDefault(label, new MonthlySpend(label, 0m)))
            .ToList();

        var total = decimal.Round(aggregates.TotalHkd, 2, MidpointRounding.ToEven);
        // 佔比按「已四捨五入的合計」算，展示加總才對得上；合計為 0 時不給佔比
        var categories = aggregates.Categories
            .Select(item => new CategorySpend(item.DictId, item.Name, decimal.Round(item.Total, 2, MidpointRounding.ToEven),
                item.Count, total == 0m ? 0m : Math.Round(item.Total / aggregates.TotalHkd, 4, MidpointRounding.ToEven)))
            .OrderByDescending(item => item.TotalHkd).ThenBy(item => item.Name, StringComparer.Ordinal)
            .ToList();
        var sites = aggregates.Sites
            .Select(item => new SiteSpend(item.DictId, item.Name, decimal.Round(item.Total, 2, MidpointRounding.ToEven), item.Count))
            .OrderByDescending(item => item.TotalHkd).ThenBy(item => item.Name, StringComparer.Ordinal)
            .ToList();

        return new SpendingStatsDto($"{start.Year:D4}-{start.Month:D2}", start, end, total,
            aggregates.ReceiptCount, aggregates.PendingRateCount, aggregates.PreviousMonthTotalHkd is { } previous
                ? decimal.Round(previous, 2, MidpointRounding.ToEven)
                : null,
            daily, monthlyTrend, categories, sites);
    }
    /// <summary>詳情：只投影需要的欄位，打開詳情才拉 OCR 原文。</summary>
    public async Task<ReceiptDetail> FindAsync(Guid id) => await repo.FindDetailAsync(id) ?? throw new KeyNotFoundException("票據不存在");

    /// <summary>把篩選裡的單一字典 id 換成「自己 + 整棵子樹」；子樹按 ParentId 走，不按識別碼前綴（識別碼會重新編號）。</summary>
    private async Task<ReceiptFilter> ExpandFilterAsync(ReceiptFilter filter, CancellationToken ct = default) => new(
        await ExpandIdsAsync(filter.DocumentTypeDictIds, ct),
        await ExpandIdsAsync(filter.TypeIds, ct),
        await ExpandIdsAsync(filter.SiteCategoryDictIds, ct),
        filter.Start, filter.End);

    private async Task<List<Guid>?> ExpandIdsAsync(List<Guid>? ids, CancellationToken ct)
        => ids is not { Count: 1 } ? ids : await dicts.SubtreeIdsAsync(ids[0], ct);
    /// <summary>寫入用：需要追蹤的整行實體（保存、識別、刪除）。</summary>
    private async Task<Receipt> FindTrackedAsync(Guid id) => await repo.FindTrackedAsync(id) ?? throw new KeyNotFoundException("票據不存在");

    private async Task<SysDict> DictAsync(Guid id, string group)
        => await dicts.EnsureEnabledAsync(id, group, "請選擇有效且啟用的分類");

    public async Task<ReceiptDetail> CreateAsync(Guid documentTypeDictId)
    {
        var documentType = await DictAsync(documentTypeDictId, "AccountingDocumentType");
        CheckModel(documentType.Value);
        var type = await PendingTypeAsync();
        var receipt = new Receipt { DocumentTypeDictId = documentType.Id, Type = type.Id };
        await repo.AddAsync(receipt);
        return await FindAsync(receipt.Id);
    }

    /// <summary>補上或更換票據原圖；有原圖後才可 OCR。更換原圖會清除舊的識別結果。</summary>
    public async Task<ReceiptDetail> AttachImageAsync(Guid id, IFormFile image)
    {
        var receipt = await FindTrackedAsync(id);
        if (receipt.OcrStatus == "Processing" && receipt.OcrStartedAt > DateTime.UtcNow.AddMinutes(-3))
            throw new InvalidOperationException("識別進行中，請稍後再更換原圖");
        var mime = await CheckImageAsync(image);
        var previous = receipt.FileItemId;
        await using var upload = image.OpenReadStream();
        var file = await files.上传Async(receipt.Type, Path.GetFileName(image.FileName), mime, image.Length, upload,
            allowDisabledType: true);
        receipt.FileItemId = file.Id;
        receipt.FileItem = file;
        receipt.OcrStatus = "NotStarted";
        receipt.OcrError = null;
        receipt.OcrResultJson = null;
        receipt.OcrText = null;
        receipt.OcrStartedAt = null;
        try { await repo.SaveAsync(receipt); }
        catch
        {
            try { await files.删除Async(file.Id); }
            catch (Exception cleanup) { logger.LogWarning(cleanup, "Receipt attach cleanup failed for {FileId}", file.Id); }
            throw;
        }
        if (previous is { } old)
        {
            // 舊圖已不再被票據引用，替換成功後清理，不影響本次保存
            try { await files.删除Async(old); }
            catch (Exception cleanup) { logger.LogWarning(cleanup, "Receipt image replacement cleanup failed for {FileId}", old); }
        }
        return await FindAsync(receipt.Id);
    }

    /// <summary>刪除票據並清理原圖；端點已限定管理員。</summary>
    public async Task DeleteAsync(Guid id)
    {
        var receipt = await FindTrackedAsync(id);
        if (receipt.OcrStatus == "Processing" && receipt.OcrStartedAt > DateTime.UtcNow.AddMinutes(-3))
            throw new InvalidOperationException("識別進行中，請稍後再刪除");
        var fileId = receipt.FileItemId;
        await repo.DeleteAsync(receipt);
        if (fileId is { } file)
        {
            // 票據已刪除，原圖不再被引用；清理失敗只記日誌，不影響刪除結果
            try { await files.删除Async(file); }
            catch (Exception cleanup) { logger.LogWarning(cleanup, "Receipt delete cleanup failed for {FileId}", file); }
        }
    }

    private async Task<SysDict> PendingTypeAsync() =>
        (await dicts.ListByGroupAsync("Accounting")).FirstOrDefault(dict => dict.Enabled && dict.Value == "pending")
        ?? throw new InvalidOperationException("請先配置 Accounting 的 pending 字典");

    private static async Task<string> CheckImageAsync(IFormFile image)
    {
        if (image.Length == 0 || image.Length > UploadLimits.ImageBytes)
            throw new InvalidOperationException($"圖片須介乎 1 byte 至 {UploadLimits.ImageBytes / 1024 / 1024} MB");
        await using var stream = image.OpenReadStream();
        return await ImageContent.DetectAsync(stream)
            ?? throw new InvalidOperationException("第一版請使用 JPEG 或 PNG 圖片");
    }

    private static void CheckModel(string value)
    {
        if (value is not ("receipt" or "invoice")) throw new InvalidOperationException("票據類型只支援 receipt / invoice");
    }

    public async Task<ReceiptDetail> UpdateAsync(Guid id, UpdateReceiptRequest request)
    {
        var receipt = await FindTrackedAsync(id);
        if (receipt.Version != request.Version) throw new DbUpdateConcurrencyException();
        if (receipt.OcrStatus == "Processing" && receipt.OcrStartedAt > DateTime.UtcNow.AddMinutes(-3))
            throw new InvalidOperationException("識別進行中，請稍後保存");
        var documentType = await DictAsync(request.DocumentTypeDictId, "AccountingDocumentType");
        CheckModel(documentType.Value);
        var type = await DictAsync(request.Type, "Accounting");
        // 必填規則與前端一致：票據類型、支出分類、地盤分類；日期、金額、幣種可稍後補
        if (request.SiteCategoryDictId is null) throw new InvalidOperationException("請選擇地盤分類");
        var siteCategory = await DictAsync(request.SiteCategoryDictId.Value, "AccountingSiteCategory");
        if (type.Value == "pending") throw new InvalidOperationException("請選擇實際支出分類，不能是「待分類」");
        if (request.Amount is <= 0) throw new InvalidOperationException("金額必須大於 0");
        if (request.Amount is > 9999999999999999.99m) throw new InvalidOperationException("金額過大");
        if (request.Amount is { } amount && amount != decimal.Round(amount, 2)) throw new InvalidOperationException("金額最多兩位小數");
        var currency = request.CurrencyCode?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(currency) && !Regex.IsMatch(currency, "^[A-Z]{3}$")) throw new InvalidOperationException("幣種須為三位英文字母，例如 HKD");
        if (request.MerchantName?.Length > 255 || request.InvoiceNumber?.Length > 100 || request.Remark?.Length > 255)
            throw new InvalidOperationException("商戶及備註最多 255 字，票據號碼最多 100 字");
        var modelChanged = receipt.DocumentTypeDictId != request.DocumentTypeDictId;
        // 折算要在改到 receipt 之前做：ResolveAsync 可能落一筆匯率並 SaveChanges，
        // 先改 receipt 的話會把「新金額 + 舊港元金額」的票據一起提交，破壞下面的事務
        var hkd = await rates.ResolveAsync(request.Amount, string.IsNullOrEmpty(currency) ? null : currency, request.ReceiptDate);
        receipt.DocumentTypeDictId = documentType.Id;
        receipt.DocumentTypeDict = documentType;
        receipt.Type = type.Id;
        receipt.TypeDict = type;
        receipt.SiteCategoryDictId = siteCategory.Id;
        receipt.SiteCategoryDict = siteCategory;
        receipt.ReceiptDate = request.ReceiptDate;
        receipt.Amount = request.Amount;
        receipt.CurrencyCode = string.IsNullOrEmpty(currency) ? null : currency;
        // 金額或幣種沒填就留空（待補），不要寫 0；折算失敗也只是留空
        receipt.HkdAmount = hkd?.Amount;
        receipt.ExchangeRate = hkd?.Rate;
        receipt.ExchangeRateDate = hkd?.RateDate;
        receipt.MerchantName = request.MerchantName?.Trim();
        receipt.InvoiceNumber = request.InvoiceNumber?.Trim();
        receipt.Remark = request.Remark?.Trim();
        if (modelChanged || receipt.OcrStatus == "Processing") receipt.OcrStatus = "NotStarted";
        await repo.InTransactionAsync(async () =>
        {
            if (receipt.FileItemId is { } fileId) await files.设置类别Async(fileId, type.Id);
            await repo.SaveAsync(receipt);
        });
        return await FindAsync(id);
    }

    /// <summary>辨識原圖並回傳建議欄位；不改寫票據資料，由使用者核對後自行填入及保存。</summary>
    public async Task<(ReceiptDetail Receipt, OcrSuggestion Fields)> RecognizeAsync(Guid id, Guid? documentTypeDictId = null)
    {
        var receipt = await FindTrackedAsync(id);
        if (receipt.FileItemId is null) throw new InvalidOperationException("尚未上傳原圖，請先上傳圖片再識別");
        if (!ocr.IsConfigured) throw new InvalidOperationException("Azure 識別服務尚未配置，原圖已保存，可手動填寫");
        var documentType = await DictAsync(documentTypeDictId ?? receipt.DocumentTypeDictId, "AccountingDocumentType");
        CheckModel(documentType.Value);
        if (!await repo.StartRecognitionAsync(receipt)) throw new DbUpdateConcurrencyException();
        try
        {
            var download = await files.下载Async(receipt.FileItemId.Value) ?? throw new InvalidOperationException("原圖不存在");
            await using var content = download.Content;
            var result = await ocr.RecognizeAsync(content, documentType.Value);
            var suggestion = Suggest(result);
            // 只存票據表需要的欄位；Azure 原始結果（pages / words / polygon）不入庫、不回前端
            receipt.OcrResultJson = JsonSerializer.Serialize(suggestion);
            receipt.OcrText = result.Text;
            receipt.OcrStatus = "Succeeded";
            await repo.SaveRecognitionAsync(receipt);
            return (await FindAsync(id), suggestion);
        }
        catch (DbUpdateConcurrencyException) { throw; }
        catch (Exception exception)
        {
            // 未列舉的異常（JSON 解析、權限、SDK 新例外…）也要收尾，否則票據會永遠卡在 Processing
            logger.LogWarning(exception, "OCR failed for receipt {ReceiptId}: {ErrorType}", receipt.Id, exception.GetType().Name);
            receipt.OcrStatus = "Failed";
            receipt.OcrError = TruncateError(exception switch
            {
                OperationCanceledException => "識別超時或請求已取消，原圖保留，請重試",
                InvalidOperationException => exception.Message,
                _ => $"識別失敗（{exception.GetType().Name}），原圖保留，請重試或手動填寫"
            });
            await repo.SaveRecognitionAsync(receipt);
            return (await FindAsync(id), EmptySuggestion());
        }
    }

    /// <summary>OcrError 欄位上限 255；超長直接截斷，不能讓收尾的寫入自己失敗。</summary>
    private static string TruncateError(string message) => message.Length <= 255 ? message : message[..255];

    private static OcrSuggestion EmptySuggestion() => new(
        new OcrField<string?>(null, null), new OcrField<DateOnly?>(null, null),
        new OcrField<decimal?>(null, null), new OcrField<string?>(null, null),
        new OcrField<string?>(null, null), null, []);

    private static OcrSuggestion Suggest(OcrResult result) => new(
        Truncate(result.MerchantName, 255),
        result.TransactionDate,
        result.Total,
        result.CurrencyCode,
        Truncate(result.InvoiceNumber, 100),
        SuggestCategory(result),
        result.ReviewFields);

    /// <summary>按票據表欄位長度截斷；置信度一併保留。</summary>
    private static OcrField<string?> Truncate(OcrField<string?> field, int maxLength) =>
        field.Value is { } value ? field with { Value = value[..Math.Min(value.Length, maxLength)] } : field;

    public static string? SuggestCategory(OcrResult result)
    {
        var receiptType = result.ReceiptType.Value;
        if (receiptType == "Meal") return "meals";
        if (receiptType?.StartsWith("Fuel&Energy", StringComparison.OrdinalIgnoreCase) == true) return "fuel";
        if (receiptType?.StartsWith("Transportation", StringComparison.OrdinalIgnoreCase) == true) return "transport";
        var matches = new List<string>();
        var text = result.Text;
        foreach (var (category, keywords) in new (string, string[])[]
        {
            ("materials", ["水泥", "鋼筋", "木材", "cement", "timber", "building material"]),
            ("transport", ["運輸", "運費", "transport", "delivery charge"]),
            ("rental", ["租賃", "租金", "rental", "equipment hire"]),
            ("fuel", ["汽油", "柴油", "diesel", "petrol"]),
            ("meals", ["餐費", "餐廳", "restaurant"])
        })
            if (keywords.Any(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase))) matches.Add(category);
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>提取圖片（ZIP）。includeDescendants=false 時不做子樹擴張，只查精確分類。</summary>
    public async Task<(Stream Content, string Name)> ExportAsync(ReceiptFilter filter, bool includeDescendants = true,
        CancellationToken ct = default)
    {
        var expanded = includeDescendants ? await ExpandFilterAsync(filter, ct) : filter;
        var receipts = await repo.ExportAsync(expanded);
        if (receipts.Count == 0) throw new KeyNotFoundException("沒有符合條件的圖片");
        if (receipts.Count > 5000 || receipts.Sum(receipt => receipt.SizeBytes) > 250L * 1024 * 1024)
            throw new InvalidOperationException("提取上限為 5000 張 / 250 MB，請縮小日期範圍");
        var siteDicts = await dicts.ListByGroupAsync("AccountingSiteCategory", ct);
        var typeDicts = await dicts.ListByGroupAsync("Accounting", ct);
        var entries = receipts.Select(receipt =>
        {
            // 文件夾用完整路徑（牛房 / 一樓），兩個上級底下的同名樓層不會擠進同一個文件夾
            var site = string.Join("/", FolderLabels(receipt.SiteCategoryDictId, receipt.SiteCategoryLabel, siteDicts).Select(SafeName));
            var type = string.Join("/", FolderLabels(receipt.Type, receipt.TypeLabel, typeDicts).Select(SafeName));
            return (receipt.FileItemId, $"{site}/{type}/"
                + $"{receipt.ReceiptDate:yyyy-MM-dd}_{receipt.Id:N}_{SafeName(receipt.FileName)}");
        }).ToList();
        return (await files.打包Async(entries), $"accounting-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip");
    }

    /// <summary>ZIP 文件夾的逐層標籤：字典項存在就回「牛房、一樓」整條路徑，否則退回保存的名稱快照。</summary>
    private static List<string> FolderLabels(Guid? id, string? fallback, List<SysDict> dicts)
    {
        var byId = dicts.ToDictionary(dict => dict.Id);
        var dict = id is null ? null : byId.GetValueOrDefault(id.Value);
        if (dict is null) return [fallback ?? "未分類"];
        var labels = new List<string> { dict.Label };
        var seen = new HashSet<Guid> { dict.Id };
        var parentId = dict.ParentId;
        while (parentId is { } current && seen.Add(current) && byId.TryGetValue(current, out var parent))
        {
            labels.Insert(0, parent.Label);
            parentId = parent.ParentId;
        }
        return labels;
    }

    public static string SafeName(string name)
    {
        var cleaned = Regex.Replace(name, "[\\\\/:*?\"<>|\\x00-\\x1f]", "_").Replace("..", "_").Trim(' ', '.');
        return string.IsNullOrEmpty(cleaned) ? "image" : cleaned[..Math.Min(cleaned.Length, 100)];
    }
}