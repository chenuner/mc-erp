namespace MC.Erp.Features.System.Services;

/// <summary>
/// 港元折算的純規則：不碰資料庫、不發 HTTP。
/// 入庫的費率一律是「1 單位外幣兌多少 HKD」。
/// </summary>
public static class ExchangeRateRules
{
    /// <summary>費率最多沿用 7 天；再舊就重新抓。</summary>
    public const int MaxStaleDays = 7;

    /// <summary>Frankfurter 回的是「1 HKD 兌多少外幣」，入庫前取倒數。</summary>
    public static decimal FromApiRate(decimal foreignPerHkd)
    {
        if (foreignPerHkd <= 0) throw new InvalidOperationException("匯率必須大於 0");
        return decimal.Round(1m / foreignPerHkd, 8, MidpointRounding.ToEven);
    }

    /// <summary>外幣金額 × 費率 → 港元金額（銀行家捨入到分）。</summary>
    public static decimal ToHkd(decimal amount, decimal rateToHkd)
        => decimal.Round(amount * rateToHkd, 2, MidpointRounding.ToEven);

    /// <summary>這筆費率能不能用來折算目標日期：不能是未來、也不能舊過 7 天。</summary>
    public static bool IsUsable(DateOnly target, DateOnly rateDate)
        => rateDate <= target && target.DayNumber - rateDate.DayNumber <= MaxStaleDays;

    /// <summary>香港今天（UTC+8，沒有夏令時）。</summary>
    public static DateOnly HkToday(DateTime utcNow) => DateOnly.FromDateTime(utcNow.AddHours(8));

    /// <summary>票據日期不能晚於今天；沒填或填未來就用今天。</summary>
    public static DateOnly ResolveDate(DateOnly? receiptDate, DateTime utcNow)
    {
        var today = HkToday(utcNow);
        return receiptDate is { } date && date <= today ? date : today;
    }

    public static bool IsHkd(string? currency)
        => string.Equals(currency?.Trim(), "HKD", StringComparison.OrdinalIgnoreCase);

    /// <summary>ISO 三碼幣別（票據保存時就是這個規則），格式不對的不要拿去打 API。</summary>
    public static bool IsCode(string? currency)
        => currency is { Length: 3 } code && code.All(character => character is >= (char)65 and <= (char)90);
}
