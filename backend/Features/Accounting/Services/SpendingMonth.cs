using System.Globalization;

namespace MC.Erp.Features.Accounting.Services;

/// <summary>
/// 工作台統計的月份規則：不碰資料庫。月份一律 <c>yyyy-MM</c>，缺省用香港當月。
/// 「今天」由呼叫方傳入（測試可控），不在這裡取系統時鐘。
/// </summary>
public static class SpendingMonth
{
    private static readonly DateOnly Earliest = new(2000, 1, 1);

    /// <summary>解析月份字串；失敗回 false 並帶出錯誤文案（由 ExceptionProblemFilter 轉 400）。</summary>
    public static bool TryParse(string? month, DateOnly today, out DateOnly start, out DateOnly end, out string? error)
    {
        start = new DateOnly(today.Year, today.Month, 1);
        end = start.AddMonths(1).AddDays(-1);
        error = null;

        if (string.IsNullOrWhiteSpace(month))
        {
            return true;
        }

        if (!DateOnly.TryParseExact(month.Trim(), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out start))
        {
            error = "月份格式不正確";
            return false;
        }

        end = start.AddMonths(1).AddDays(-1);
        var current = new DateOnly(today.Year, today.Month, 1);
        if (start > current)
        {
            error = "月份不能晚於當月";
            return false;
        }

        if (start < Earliest)
        {
            error = "月份不能早於 2000-01";
            return false;
        }

        return true;
    }

    /// <summary>近 N 個月窗口的第一天（含當月），跨年靠 AddMonths 自然回退。</summary>
    public static DateOnly TrendStart(DateOnly monthStart, int months = 12) => monthStart.AddMonths(-(months - 1));
}
