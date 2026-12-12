namespace MC.Erp.Features.Accounting.Services;

/// <summary>工作台支出統計：本月 KPI + 每日 + 近 12 個月 + 分類 + 地盤。金額一律港元，已按 2 位小數四捨六入。</summary>
/// <param name="Share">佔本月總額的比例，0–1、4 位小數；只在本月有金額時才有意義。</param>
public sealed record SpendingStatsDto(string Month, DateOnly MonthStart, DateOnly MonthEnd,
    decimal TotalHkd, int ReceiptCount, int PendingRateCount, decimal? PreviousMonthTotalHkd,
    IReadOnlyList<DailySpend> Daily, IReadOnlyList<MonthlySpend> MonthlyTrend,
    IReadOnlyList<CategorySpend> Categories, IReadOnlyList<SiteSpend> Sites);

/// <summary>一天一行；沒有票據的日子回 0，前端日曆直接鋪。</summary>
public sealed record DailySpend(DateOnly Date, decimal TotalHkd, int Count);

/// <summary>一個月的合計，月份格式 <c>yyyy-MM</c>；沒有票據的月份補 0。</summary>
public sealed record MonthlySpend(string Month, decimal TotalHkd);

/// <summary>分類排行一行。Count 只算有港元金額的票據，與 TotalHkd 口徑一致。</summary>
public sealed record CategorySpend(Guid DictId, string Name, decimal TotalHkd, int Count, decimal Share);

/// <summary>地盤排行一行；DictId 為 null 代表「未指定」，固定排最後。</summary>
public sealed record SiteSpend(Guid? DictId, string Name, decimal TotalHkd, int Count);

/// <summary>Repository 一次查回來的原始聚合（未補日曆、未算佔比、未補 12 個月），組裝在 ReceiptService。</summary>
public sealed record SpendingAggregates(List<DailySpend> Daily, List<MonthlySpend> Trend,
    List<(Guid DictId, string Name, decimal Total, int Count)> Categories,
    List<(Guid? DictId, string Name, decimal Total, int Count)> Sites,
    decimal TotalHkd, int ReceiptCount, int PendingRateCount, decimal? PreviousMonthTotalHkd);
