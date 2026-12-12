using System.Globalization;
using System.Text.Json;

namespace MC.Erp.Common.Infrastructure.ExchangeRates;

/// <summary>一筆 Frankfurter 報價；Rate 保持 API 原值＝「1 HKD 兌多少 Currency」。</summary>
public sealed record FrankfurterRate(DateOnly Date, string Currency, decimal Rate);

/// <summary>
/// Frankfurter（歐洲央行）公開匯率：免費、無 key、ECB 每個交易日發布。
/// 所有請求固定 base=hkd，回傳的是「1 HKD 等於幾個外幣」，入庫前由 ExchangeRateRules 取倒數。
/// </summary>
public sealed class FrankfurterClient(HttpClient http)
{
    public const string BaseAddress = "https://api.frankfurter.dev/";

    public Task<IReadOnlyList<FrankfurterRate>> GetDayAsync(IReadOnlyList<string> currencies, DateOnly date, CancellationToken ct = default)
        => GetAsync(BuildQuery(currencies, $"date={date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"), ct);

    public Task<IReadOnlyList<FrankfurterRate>> GetRangeAsync(IReadOnlyList<string> currencies, DateOnly from, DateOnly to, CancellationToken ct = default)
        => GetAsync(BuildQuery(currencies,
            $"from={from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&to={to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"), ct);

    /// <summary>解析 v2 回應；非陣列 JSON 讓 JsonException 直接冒出，由服務層統一吞掉。</summary>
    public static IReadOnlyList<FrankfurterRate> Parse(string json)
    {
        var payload = JsonSerializer.Deserialize<List<Payload>>(json, JsonSerializerOptions.Web) ?? [];
        return payload
            .Where(row => !string.IsNullOrWhiteSpace(row.Quote) && row.Rate > 0)
            .Select(row => new FrankfurterRate(row.Date, row.Quote!.Trim().ToUpperInvariant(), row.Rate))
            .ToList();
    }

    private async Task<IReadOnlyList<FrankfurterRate>> GetAsync(string query, CancellationToken ct)
    {
        using var response = await http.GetAsync($"v2/providers/ecb/rates?base=hkd&{query}", ct);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct));
    }

    private static string BuildQuery(IReadOnlyList<string> currencies, string range)
        => $"quotes={string.Join(',', currencies)}&{range}";

    private sealed record Payload(DateOnly Date, string? Quote, decimal Rate);
}
