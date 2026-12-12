using MC.Erp.Common.Infrastructure.ExchangeRates;
using MC.Erp.Features.System.Entities;
using MC.Erp.Features.System.Repositories;

namespace MC.Erp.Features.System.Services;

/// <summary>折算結果：港元金額、使用的費率（1 外幣 = X HKD）、實際匯率日。</summary>
public sealed record ConvertedAmount(decimal Amount, decimal Rate, DateOnly RateDate);

/// <summary>匯率頁資料：區間內匯率、待補票據張數、最後一次抓取時間。</summary>
public sealed record ExchangeRateListResponse(List<ExchangeRateRow> Items, int PendingReceipts, DateTime? LastFetchedAt);

/// <summary>同步結果：真正寫入 / 因已存在而略過 / 抓取失敗的天數。</summary>
public sealed record SyncExchangeRatesResult(int Stored, int Skipped, int FailedDays);

/// <summary>回填結果：已補 / 仍缺 / 因匯率拿不到而失敗。</summary>
public sealed record BackfillHkdResult(int Updated, int StillPending, int Failed);

public sealed class ExchangeRateService(ExchangeRateRepository repo, FrankfurterClient client, ILogger<ExchangeRateService> logger)
{
    /// <summary>目前開放的幣種；票據只可能出現這幾種。</summary>
    public static readonly string[] KnownCurrencies = ["CNY", "USD"];

    /// <summary>
    /// 把票據金額折算成港元：先用本地 7 天內的匯率，不夠新才打 Frankfurter。
    /// 匯率拿不到一律回 null（票據照樣保存，之後回填），不能擋住使用者的保存動作。
    /// </summary>
    public async Task<ConvertedAmount?> ResolveAsync(decimal? amount, string? currency, DateOnly? receiptDate, CancellationToken ct = default)
    {
        if (amount is not { } value || value <= 0) return null;
        var code = currency?.Trim().ToUpperInvariant() ?? "";
        if (!ExchangeRateRules.IsCode(code)) return null;
        var target = ExchangeRateRules.ResolveDate(receiptDate, DateTime.UtcNow);
        if (ExchangeRateRules.IsHkd(code)) return new ConvertedAmount(value, 1m, target);   // HKD 不查表、不打 API
        var local = await repo.LatestAsync(code, target);
        if (local is not null && ExchangeRateRules.IsUsable(target, local.RateDate))
            return new ConvertedAmount(ExchangeRateRules.ToHkd(value, local.RateToHkd), local.RateToHkd, local.RateDate);
        try
        {
            var fetched = await client.GetDayAsync([code], target, ct);
            var quote = fetched.FirstOrDefault(rate => rate.Currency == code);
            if (quote is null)
            {
                logger.LogWarning("Exchange rate API has no {Currency} quote for {Date}", code, target);
                return null;
            }
            var rate = ExchangeRateRules.FromApiRate(quote.Rate);
            await repo.InsertManyAsync([new ExchangeRate
            {
                CurrencyCode = quote.Currency, RateDate = quote.Date, RateToHkd = rate,
                Source = "ECB", FetchedAt = DateTime.UtcNow
            }]);
            return new ConvertedAmount(ExchangeRateRules.ToHkd(value, rate), rate, quote.Date);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            // 匯率拿不到不能擋票據保存：留空待補，之後回填
            logger.LogWarning(exception, "Exchange rate fetch failed for {Currency} on {Date}", code, target);
            return null;
        }
    }

    /// <summary>
    /// 手動同步指定區間：逐幣種抓 ECB 匯率補進本地表，只補缺少的 (幣別, 日期)，不覆蓋已有數據。
    /// 單一幣種抓取失敗只記 Warning 並計入失敗天數，不讓整次同步失敗。
    /// </summary>
    public async Task<SyncExchangeRatesResult> SyncAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (from > to) throw new InvalidOperationException("開始日期不能晚於結束日期");
        var today = ExchangeRateRules.HkToday(DateTime.UtcNow);
        if (to > today) to = today;
        if (to.DayNumber - from.DayNumber + 1 > 366) throw new InvalidOperationException("同步區間最多 366 天");
        var pending = await repo.PendingCurrenciesAsync();
        var currencies = pending
            .Select(code => code.Trim().ToUpperInvariant())
            .Where(code => !ExchangeRateRules.IsHkd(code) && ExchangeRateRules.IsCode(code))
            .Concat(KnownCurrencies)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToList();

        var stored = 0;
        var skipped = 0;
        var failedDays = 0;
        foreach (var code in currencies)
        {
            try
            {
                var fetched = await client.GetRangeAsync([code], from, to, ct);
                var quotes = fetched.Where(quote => !ExchangeRateRules.IsHkd(quote.Currency)).ToList();
                var existing = await repo.ExistingKeysAsync([code], from, to);
                var fresh = quotes.Where(quote => !existing.Contains((quote.Currency, quote.Date)))
                    .Select(quote => new ExchangeRate
                    {
                        CurrencyCode = quote.Currency, RateDate = quote.Date,
                        RateToHkd = ExchangeRateRules.FromApiRate(quote.Rate), Source = "ECB",
                        FetchedAt = DateTime.UtcNow
                    }).ToList();
                skipped += quotes.Count - fresh.Count;
                stored += await repo.InsertManyAsync(fresh);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                logger.LogWarning(exception, "Exchange rate sync failed for {Currency} {From}..{To}", code, from, to);
                failedDays += to.DayNumber - from.DayNumber + 1;
            }
        }

        return new SyncExchangeRatesResult(stored, skipped, failedDays);
    }

    /// <summary>
    /// 回填「有金額但沒有港元金額」的歷史票據；匯率沿用同一套「先本地、後 Frankfurter」的規則。
    /// 一張失敗只影響那一張，不中斷整批。
    /// </summary>
    public async Task<BackfillHkdResult> BackfillAsync(DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var pending = await repo.PendingReceiptsAsync(from, to);
        if (pending.Count == 20000) logger.LogWarning("回填一次最多 20000 張，請分批指定日期");
        var updated = 0;
        var failed = 0;
        // 同一個 (幣種, 折算日) 只查一次，包括查不到（null）的結果；
        // 不然 API 斷線時每張票據都要等一次 10 秒 timeout
        var resolved = new Dictionary<(string Currency, DateOnly Date), ConvertedAmount?>();
        foreach (var receipt in pending)
        {
            var currency = receipt.CurrencyCode.Trim().ToUpperInvariant();
            var anchor = ExchangeRateRules.ResolveDate(receipt.ReceiptDate, DateTime.UtcNow);
            if (!resolved.TryGetValue((currency, anchor), out var rate))
            {
                rate = await ResolveAsync(receipt.Amount, currency, anchor, ct);
                resolved[(currency, anchor)] = rate;
            }
            if (rate is null)
            {
                failed++;
                continue;
            }
            // 快取的是匯率，港元金額要用每張票據自己的金額重算
            var hkd = ExchangeRateRules.ToHkd(receipt.Amount, rate.Rate);
            if (await repo.ApplyConversionAsync(receipt.Id, receipt.Amount, currency, hkd, rate.Rate, rate.RateDate) > 0)
                updated++;
        }
        var stillPending = await repo.PendingCountAsync();
        logger.LogInformation("Backfill finished: {Updated} updated, {Failed} failed, {StillPending} still pending",
            updated, failed, stillPending);
        return new BackfillHkdResult(updated, stillPending, failed);
    }

    public async Task<ExchangeRateListResponse> ListAsync(DateOnly? from, DateOnly? to, string? currency, CancellationToken ct = default)
    {
        var today = ExchangeRateRules.HkToday(DateTime.UtcNow);
        var end = to is { } upper && upper <= today ? upper : today;
        var start = from ?? end.AddDays(-29);
        if (start > end) throw new InvalidOperationException("開始日期不能晚於結束日期");
        var code = string.IsNullOrWhiteSpace(currency) ? null : currency.Trim().ToUpperInvariant();
        if (code is not null && !ExchangeRateRules.IsCode(code)) throw new InvalidOperationException("幣種格式不正確");
        return new ExchangeRateListResponse(
            await repo.InRangeAsync(start, end, code),
            await repo.PendingCountAsync(),
            await repo.LastFetchedAtAsync());
    }
}
