using MC.Erp.Common.Infrastructure.ExchangeRates;
using MC.Erp.Features.System.Entities;
using MC.Erp.Features.System.Repositories;

namespace MC.Erp.Features.System.Services;

/// <summary>折算結果：港元金額、使用的費率（1 外幣 = X HKD）、實際匯率日。</summary>
public sealed record ConvertedAmount(decimal Amount, decimal Rate, DateOnly RateDate);

/// <summary>匯率頁資料：區間內匯率、待補票據張數、最後一次抓取時間。</summary>
public sealed record ExchangeRateListResponse(List<ExchangeRateRow> Items, int PendingReceipts, DateTime? LastFetchedAt);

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
        if (code.Length == 0) return null;
        var target = ExchangeRateRules.ResolveDate(receiptDate, DateTime.UtcNow);
        if (ExchangeRateRules.IsHkd(code)) return new ConvertedAmount(value, 1m, target);   // HKD 不查表、不打 API
        var local = await repo.LatestAsync(code, target);
        if (local is not null && ExchangeRateRules.IsUsable(target, local.RateDate))
            return new ConvertedAmount(ExchangeRateRules.ToHkd(value, local.RateToHkd), local.RateToHkd, local.RateDate);
        try
        {
            var fetched = await client.GetDayAsync([code], target, ct);
            var quote = fetched.FirstOrDefault(rate => rate.Currency == code);
            if (quote is null) return null;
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

    public async Task<ExchangeRateListResponse> ListAsync(DateOnly? from, DateOnly? to, string? currency, CancellationToken ct = default)
    {
        var end = to ?? ExchangeRateRules.HkToday(DateTime.UtcNow);
        var start = from ?? end.AddDays(-29);
        if (start > end) throw new InvalidOperationException("開始日期不能晚於結束日期");
        var code = string.IsNullOrWhiteSpace(currency) ? null : currency.Trim().ToUpperInvariant();
        return new ExchangeRateListResponse(
            await repo.InRangeAsync(start, end, code),
            await repo.PendingCountAsync(),
            await repo.LastFetchedAtAsync());
    }
}
