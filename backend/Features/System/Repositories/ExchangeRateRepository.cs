using MC.Erp.Data;
using MC.Erp.Features.Accounting.Entities;
using MC.Erp.Features.System.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MC.Erp.Features.System.Repositories;

/// <summary>匯率頁的一行：1 單位 Currency 兌多少 HKD。</summary>
public sealed record ExchangeRateRow(DateOnly Date, string Currency, decimal RateToHkd, string Source, DateTime FetchedAt);

/// <summary>待補港幣折算的票據（有金額、有幣種，但沒有港元金額）。</summary>
public sealed record PendingReceipt(Guid Id, decimal Amount, string CurrencyCode, DateOnly? ReceiptDate);

public sealed class ExchangeRateRepository(ErpDbContext db, IHttpContextAccessor context)
{
    private CancellationToken Token => context.HttpContext?.RequestAborted ?? default;

    /// <summary>某幣種在指定日期（含）之前最近的一筆匯率。</summary>
    public Task<ExchangeRate?> LatestAsync(string currency, DateOnly onOrBefore) => db.ExchangeRates
        .AsNoTracking()
        .Where(rate => rate.CurrencyCode == currency && rate.RateDate <= onOrBefore)
        .OrderByDescending(rate => rate.RateDate)
        .FirstOrDefaultAsync(Token);

    public async Task<List<ExchangeRateRow>> InRangeAsync(DateOnly from, DateOnly to, string? currency)
    {
        var query = db.ExchangeRates.AsNoTracking()
            .Where(rate => rate.RateDate >= from && rate.RateDate <= to);
        if (!string.IsNullOrWhiteSpace(currency)) query = query.Where(rate => rate.CurrencyCode == currency);

        return await query
            .OrderByDescending(rate => rate.RateDate)
            .ThenBy(rate => rate.CurrencyCode)
            .Select(rate => new ExchangeRateRow(rate.RateDate, rate.CurrencyCode, rate.RateToHkd, rate.Source, rate.FetchedAt))
            .ToListAsync(Token);
    }

    /// <summary>已存在的 (幣種, 日期) 組合，用來跳過重複同步。</summary>
    public async Task<HashSet<(string Currency, DateOnly Date)>> ExistingKeysAsync(
        IReadOnlyCollection<string> currencies, DateOnly from, DateOnly to)
    {
        var rows = await db.ExchangeRates.AsNoTracking()
            .Where(rate => rate.RateDate >= from && rate.RateDate <= to && currencies.Contains(rate.CurrencyCode))
            .Select(rate => new { rate.CurrencyCode, rate.RateDate })
            .ToListAsync(Token);
        return rows.Select(row => (row.CurrencyCode, row.RateDate)).ToHashSet();
    }

    /// <summary>票據裡出現過、但還沒折算的幣種。</summary>
    public async Task<List<string>> PendingCurrenciesAsync() => await db.Receipts.AsNoTracking()
        .Where(receipt => receipt.HkdAmount == null && receipt.Amount != null
            && receipt.CurrencyCode != null && receipt.CurrencyCode != "")
        .Select(receipt => receipt.CurrencyCode!)
        .Distinct()
        .ToListAsync(Token);

    public Task<int> PendingCountAsync() => Pending().CountAsync(Token);

    /// <summary>單次回填上限 2 萬張，超過請分批指定日期。</summary>
    public Task<List<PendingReceipt>> PendingReceiptsAsync(DateOnly? from, DateOnly? to) => Pending().AsNoTracking()
        .Where(receipt => from == null || receipt.ReceiptDate >= from)
        .Where(receipt => to == null || receipt.ReceiptDate <= to)
        .OrderBy(receipt => receipt.ReceiptDate).ThenBy(receipt => receipt.Id)
        .Take(20000)
        .Select(receipt => new PendingReceipt(receipt.Id, receipt.Amount!.Value, receipt.CurrencyCode!, receipt.ReceiptDate))
        .ToListAsync(Token);

    public Task<DateTime?> LastFetchedAtAsync() => db.ExchangeRates.MaxAsync(rate => (DateTime?)rate.FetchedAt, Token);

    public async Task<int> InsertManyAsync(IReadOnlyCollection<ExchangeRate> rows)
    {
        if (rows.Count == 0) return 0;
        db.ExchangeRates.AddRange(rows);
        try { await db.SaveChangesAsync(Token); return rows.Count; }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: "23505" })
        {
            // 併發同步會撞唯一索引。逐行重試，只 detach 匯率實體：
            // 不能 ChangeTracker.Clear()——同一個 scope 裡 Receipt 還在追蹤，清了就保存不了票據。
            foreach (var row in rows) db.Entry(row).State = EntityState.Detached;
            var inserted = 0;
            foreach (var row in rows)
            {
                if (await db.ExchangeRates.AnyAsync(item => item.CurrencyCode == row.CurrencyCode && item.RateDate == row.RateDate, Token)) continue;
                db.ExchangeRates.Add(row);
                try { await db.SaveChangesAsync(Token); inserted++; }
                catch (DbUpdateException) { db.Entry(row).State = EntityState.Detached; }
            }
            return inserted;
        }
    }

    /// <summary>
    /// 回填用：刻意不改 Version / UpdatedAt——回填不是使用者保存，不該讓別人手上的版本失效。
    /// 條件裡重驗「仍是待補、且金額與幣種沒被別人改過」，避免回填蓋掉使用者剛保存的折算結果。
    /// </summary>
    public Task<int> ApplyConversionAsync(Guid receiptId, decimal amount, string currency, decimal hkdAmount, decimal rate, DateOnly rateDate) => db.Receipts
        .Where(receipt => receipt.Id == receiptId && receipt.HkdAmount == null
            && receipt.Amount == amount && receipt.CurrencyCode == currency)
        .ExecuteUpdateAsync(setters => setters
            .SetProperty(receipt => receipt.HkdAmount, hkdAmount)
            .SetProperty(receipt => receipt.ExchangeRate, rate)
            .SetProperty(receipt => receipt.ExchangeRateDate, rateDate), Token);

    private IQueryable<Receipt> Pending() => db.Receipts.Where(receipt => receipt.HkdAmount == null && receipt.Amount != null
        && receipt.CurrencyCode != null && receipt.CurrencyCode != "");
}
